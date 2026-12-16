using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

// Effects of visiting adventure-map objects: the visit dispatch 00b02740 (switch on the building type) and the
// classes' own visit slots, with numbers from DefaultStats.xdb and the objects' data. Each rule cites its exe
// address; what is not traced is marked TODO(exe).
public sealed partial class Adventure
{
    /// <summary>Handles whatever is on the hero's tile (towns, pickups, buildings). Returns false if nothing was there.</summary>
    bool VisitTile(HeroState h, Tile t)
    {
        bool any = false;
        if (TownAt(t) is { } town)
        {
            if (ScriptHooks != null && ScriptHooks.InterceptVisit(h, O(town.Object))) Emit(new ObjectVisited(h.Id, town.Object, "script"));
            else VisitTown(h, town);
            any = true;
        }
        foreach (var o in ObjectsAt(t).ToList())
        {
            if (o.Kind == ObjectKind.Town) continue;
            if (ScriptHooks != null && ScriptHooks.InterceptVisit(h, o))
            {
                Emit(new ObjectVisited(h.Id, o.Index, "script"));
                any = true;
                continue;
            }
            Visit(h, o);
            any = true;
            if (S.Battle != null || S.Choice != null) break;
        }
        return any;
    }

    void Visit(HeroState h, MapObject o)
    {
        var os = S.Obj(o.Index);
        var p = PlayerByIndex(h.Owner)!;
        // Guarded objects (artifacts, mines, banks…) must be fought for first.
        // Creature banks (009ccce0) ask by their SearchDialog mode; a guarded one never reaches the building visit.
        if (os.Guards.Count > 0 && o.Kind == ObjectKind.Building && AdventureDb.BankFor(o.Shared.Type) is { } guardedBank)
        {
            OfferBank(h, o, os, Db.Banks.GetValueOrDefault(guardedBank));
            return;
        }
        // A guarded dwelling (009a5c30): unless its owner is the visitor's ally (00a85030), the yes / no question RPGRoot
        // ADVENTURE_DO_YOU_WANT_TO_FIGHT_GUARDS (entry 009a7980, 005a5d90 type 6) comes before the fight.
        if (os.Guards.Count > 0 && o.Kind == ObjectKind.Dwelling && !Allied(os.Owner, p.Index))
        {
            Offer(h, o, "fight_guards");
            return;
        }
        // Troops an enemy left in its flagged building defend it.
        if (IsArmyHolder(o) && os.Owner >= 0 && !Allied(os.Owner, p.Index) && os.Army.Live().Any())
        {
            if (Refused(h, -1, o.Index)) return;
            StartBattle(h, -1, o.Index, h.Pos, os.Army.Live().Select(g => g.Snapshot()).ToList(), siege: false);
            return;
        }
        // A dwelling that got here is its owner's or an ally's: 009a5c30 goes on to the ordinary visit, guards or not.
        if (os.Guards.Count > 0 && o.Kind is not (ObjectKind.Monster or ObjectKind.Dwelling))
        {
            if (Refused(h, -1, o.Index)) return;
            StartBattle(h, -1, o.Index, h.Pos, os.Guards.Select(g => new Stack(g.Creature, g.Count)).ToList(), siege: false);
            return;
        }
        switch (o.Kind)
        {
            case ObjectKind.Treasure: VisitTreasure(h, p, o, os); break;
            case ObjectKind.Artifact:
                // The map object's artifact object (004ec660: its spell, see SetupObject) goes to the hero (hero
                // vf 0x84); a scroll is a worn book entry (00b541f0), not a learned spell.
                // 004eca90: RPGRoot TT_ARTIFACT_FOUND flies over the hero, then the artifact's box (009c8990).
                if (os.ArtifactId != null) { Emit(new ObjectVisited(h.Id, -1, "artifact_found")); GiveArtifact(h, os.ArtifactId, os.SpellId, announce: true); }
                RemoveObject(o.Index);
                break;
            case ObjectKind.Mine:
            case ObjectKind.DwarvenWarren:
            case ObjectKind.AbandonedMine:
            {
                // The owner's visit opens the garrison screen (CGarrisonDialogLogEntry, 005a5d90 case 0x1c) to leave guards.
                bool own = os.Owner == p.Index;
                // CAdvMapMine 00b08d40 / CAdvMapMineBase (and the Warren) 00ce3310 / CAdvMapAbanMine 008b5a80: a mine of an
                // allied player (00a85030: the old and new owners' teams, world vf 0x68 → vf 0x14) is left as it is.
                if (!own && Allied(os.Owner, p.Index)) break;
                Capture(o, os, p);
                if (own) Emit(new ObjectVisited(h.Id, o.Index, "garrison"));
                else HauntMine(h, o, os);
                break;
            }
            case ObjectKind.Garrison:
                Capture(o, os, p);
                // A hero standing on the garrison's cell is in its holder (008dde10 → 00ca4870 on his step there); after a
                // fight for it the step's entry was held back (HolderStep), so he enters now.
                if (h.Pos == o.FirstActiveTile && h.InGarrison == null && h.InSanctuary == null && !h.InBoat) EnterGarrison(h, o);
                Emit(new ObjectVisited(h.Id, o.Index, "garrison"));
                break;
            case ObjectKind.Dwelling:
                // exe 005a5d90 case 3 (CHeroVisitDwellingDialogLogEntry): every visit opens the hire screen.
                Capture(o, os, p);
                Emit(new ObjectVisited(h.Id, o.Index, "dwelling"));
                break;
            case ObjectKind.Shipyard:
                // CAdvMapShipyard has no IAdvMapFlagged part (RTTI hierarchy), so a visit does not flag it.
                VisitShipyard(h, o);
                break;
            case ObjectKind.Shrine:
                VisitShrine(h, p, o, os);
                break;
            case ObjectKind.Tent:
                // AdvMapTentShared messagesFileRef: keymaster [2] first_visit / [3] second_visit;
                // border guard [2] nopass / [3] pass ("Do you wish to pass at this time?").
                if (o.Shared.Type == "BUILDING_KEYMASTER_TENT")
                    Emit(new ObjectVisited(h.Id, o.Index, p.Keys.Add(o.Shared.Color) ? $"key:{o.Shared.Color}" : $"key_again:{o.Shared.Color}"));
                else if (p.Keys.Contains(o.Shared.Color)) Offer(h, o, "border_guard");
                else Emit(new ObjectVisited(h.Id, o.Index, "border_guard_closed"));
                break;
            case ObjectKind.Prison:
                FreePrisoner(h, o);
                break;
            case ObjectKind.Building:
                VisitBuilding(h, p, o, os);
                break;
            case ObjectKind.SeerHut:
                VisitSeerHut(h, o);
                break;
            case ObjectKind.Sphinx:
                VisitSphinx(h, o);
                break;
            case ObjectKind.HillFort:
            case ObjectKind.Sign:
            case ObjectKind.Cartographer:
                // Interactive or scripted objects: reported to the client/script layer.
                Emit(new ObjectVisited(h.Id, o.Index, o.Shared.Type));
                break;
        }
    }

    /// <summary>Flagged buildings that hold an owner's army (005ff8f0 own-building case).</summary>
    static bool IsArmyHolder(MapObject o) => o.Kind is ObjectKind.Mine or ObjectKind.AbandonedMine or ObjectKind.DwarvenWarren or ObjectKind.Garrison;

    void Capture(MapObject o, ObjState os, PlayerState p)
    {
        if (os.Owner == p.Index) return;
        // CAdvMapGarrison's capture 00ca4480: a new owner who is no ally of the old one (00a85030) makes the army
        // collectable (+0x12c = 1) whatever the map said.
        if (o.Kind == ObjectKind.Garrison && !Allied(os.Owner, p.Index) && !MapArmyCollectable(o)) os.ArmyCollectable = true;
        os.Owner = p.Index;
        if (o.Kind == ObjectKind.AbandonedMine && os.ResourceKind < 0) os.ResourceKind = AbandonedMineResource(o);
        if (o.Kind == ObjectKind.AbandonedMine) RerollAbandonedMineGuards(o, os);
        RumourCaptured(o, p.Index);
        Emit(new ObjectCaptured(o.Index, p.Index));
        RevealCaptured(p, o.Pos);   // 004530e0 → 00451f90: 12 around the object, shared with allies
        ObjEventOwnerChanged();   // checker slot 11
    }

    void RemoveObject(int index)
    {
        S.Obj(index).Removed = true;
        Emit(new ObjectRemoved(index));
    }

    /// <summary>
    /// Fortunate Adventurer on a treasure amount (CHero vcall 0x178 = FUN_00b4b540): with skill 0x21 the amount
    /// grows by max(1, 008e7840(state, 5, 25) · amount / 100) — for a treasure the state is the treasure's stream after
    /// its amount draw (<see cref="TreasureDraw"/>); other callers' states are not traced (the game RNG here).
    /// </summary>
    int FortunateAdventurer(HeroState h, int amount, int? state = null)
    {
        if (!h.HasPerk(FortunateAdventurerPerk)) return amount;
        int r = state is { } st ? ExeHashRandom.Range(st, 5, 25) : S.Rng.Range(5, 25);
        return amount + Math.Max(1, r * amount / 100);
    }

    // Treasure visit 00a82c40 with the rewards of FUN_00a82720 (the amount goes through vcall 0x178, see above).
    void VisitTreasure(HeroState h, PlayerState p, MapObject o, ObjState os)
    {
        int fa = TreasureDraw(o).State;
        switch (o.Shared.Type)
        {
            case "TREASURE_SOULSTONE":
                if (SoulstoneHook?.Invoke(p.Index, o.Pos) == true) RemoveObject(o.Index);
                break;
            case "TREASURE_CAMPFIRE":
            {
                int n = FortunateAdventurer(h, os.Amount, fa);
                GiveOne(p, os.ResourceKind, n);
                GiveOne(p, Purse.Gold, 100 * n);
                RemoveObject(o.Index);
                break;
            }
            case "TREASURE_CHEST":
            {
                if (os.ArtifactId != null) { GiveArtifact(h, os.ArtifactId); RemoveObject(o.Index); break; }
                // Gold (amount' + 1) · 500 with amount' after vcall 0x178; experience amount · 500 through the
                // hero's experience modifiers (vcall 0x19c), added unchanged by CTakeChestCmd (00426c60, +0x198).
                int a = os.Variant + 1;
                int gold = (FortunateAdventurer(h, a, fa) + 1) * 500;
                int exp = (int)ExperienceModifiers(h, a * 500L);
                S.Choice = new PendingChoice { Kind = "chest", Hero = h.Id, Object = o.Index, Gold = gold, Experience = exp };
                Emit(new ChoiceOffered("chest", h.Id, o.Index, gold, exp));
                break;
            }
            case "TREASURE_FLOATSAM":
                // amount' 2: 5 wood; 3: 5 wood + 200 gold; 4: 10 wood + 500 gold; anything else nothing.
                switch (FortunateAdventurer(h, os.Variant + 1, fa))
                {
                    case 2: GiveOne(p, Purse.Wood, 5); break;
                    case 3: GiveOne(p, Purse.Wood, 5); GiveOne(p, Purse.Gold, 200); break;
                    case 4: GiveOne(p, Purse.Wood, 10); GiveOne(p, Purse.Gold, 500); break;
                    default: Emit(new ObjectVisited(h.Id, o.Index, "msg:2")); break;   // 00a82c40: nothing in the purse → [2]
                }
                RemoveObject(o.Index);
                break;
            case "TREASURE_SEA_CHEST":
                // 1500 gold unless amount' is 1.
                if (FortunateAdventurer(h, os.Variant + 1, fa) != 1) GiveOne(p, Purse.Gold, 1500);
                else Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));   // 00a82c40: nothing in the purse → [2]
                RemoveObject(o.Index);
                break;
            case "TREASURE_SHIPWRECK":
                if (os.ArtifactId != null) GiveArtifact(h, os.ArtifactId);
                else if (os.Amount > 0) GiveOne(p, Purse.Gold, os.Amount);
                RemoveObject(o.Index);
                break;
            default:
                if (os.ResourceKind >= 0 && os.Amount > 0) GiveOne(p, os.ResourceKind, FortunateAdventurer(h, os.Amount, fa));
                RemoveObject(o.Index);
                break;
        }
    }

    // ------------------------------------------------------------------ buildings

    void VisitBuilding(HeroState h, PlayerState p, MapObject o, ObjState os)
    {
        var adv = Db.Stats.Root.Element("adventure");
        string type = o.Shared.Type;
        if (AdventureDb.BankFor(type) is { } bankId) { VisitBank(h, p, o, os, bankId); return; }
        switch (type)
        {
            // 00b02740 cases 0x32..0x35: once per hero (vcall 0x1f4, else [3]), FUN_00b01980 raises the attributes
            // DefaultStats RaiseAttributesBuildings lists for the building type.
            case "BUILDING_MERCENARY_CAMP":
            case "BUILDING_MARLETTO_TOWER":
            case "BUILDING_STAR_AXIS":
            case "BUILDING_GARDEN_OF_REVELATION":
                OncePerHero(h, o, () => RaiseAttributes(h, type));
                break;
            // Case 0x36: 1000 experience through the hero's modifiers (vcall 0x19c, then +0x198).
            case "BUILDING_LEARNING_STONE": OncePerHero(h, o, () => GainExperience(h, 1000)); break;
            case "BUILDING_ARENA":
                OncePerHero(h, o, () => Offer(h, o, "attack_or_defence_2"));
                break;
            case "BUILDING_WAR_ACADEMY":
                OncePerHero(h, o, () => Offer(h, o, "attack_or_defence_1"));
                break;
            case "BUILDING_SCHOOL_OF_MAGIC":
                OncePerHero(h, o, () => Offer(h, o, "spellpower_or_knowledge_1"));
                break;
            case "BUILDING_LIBRARY_OF_ENLIGHTENMENT":
                // Case 0x6a: visited → [3]; level 10+ (vcall 0x20) or skill 0x29 (Wisdom) in the hero's list (vcall
                // 0x188) → RaiseAttributesBuildings and [2]; otherwise [4] FirstVisitForbidden.
                if (h.VisitedOnce.Contains(o.Index)) { Emit(new Message("already_visited", "Already visited.")); break; }
                if (h.Level < 10 && h.MasteryOf("HERO_SKILL_WISDOM") == Mastery.None && !h.HasPerk("HERO_SKILL_WISDOM"))
                {
                    Emit(new ObjectVisited(h.Id, o.Index, "msg:4"));
                    break;
                }
                OncePerHero(h, o, () => RaiseAttributes(h, type));
                break;

            // Next-battle morale/luck and movement locations (p.261-264).
            case "BUILDING_NOMADS_SHAMAN":
                // 00b02740 case 0x76 → 00af9d30(…, 10): +10 to the hit points percent ([4]) until the next battle.
                BattleBonusVisit(h, o, (4, 10));
                break;
            case "BUILDING_FORTUITOUS_SANCTUARY":
                // Case 0x77: the day counter (world vfunc 0xa8) % 7 picks the bonus (jump table 00b06618).
                BattleBonusVisit(h, o, (S.DayOfWeek - 1) switch
                {
                    0 => new[] { (2, 3) },          // 00af9ba0: attack +3
                    1 => new[] { (1, 1) },          // 00af9a10: morale +1
                    2 => new[] { (3, 3) },          // defence +3
                    3 => new[] { (0, 1) },          // luck +1
                    4 => new[] { (5, 1) },          // 00af9e80: initiative +1
                    5 => new[] { (2, 2), (3, 2) },  // attack +2, defence +2
                    _ => new[] { (6, 1) },          // speed +1
                });
                break;
            case "BUILDING_BUOY": OncePerHero(h, o, () => h.NextBattleMorale += 1, untilBattle: true); break;
            case "BUILDING_FAERIE_RING": OncePerHero(h, o, () => h.NextBattleLuck += 1, untilBattle: true); break;
            case "BUILDING_MERMAIDS": OncePerHero(h, o, () => h.NextBattleLuck += 1, untilBattle: true); break;
            case "BUILDING_FONTAIN_OF_FORTUNE":
                // 00b03035: luck = rng & 3, 0 → −1 (+1 instead with Fortunate Adventurer, skill 0x21).
                OncePerHero(h, o, () =>
                {
                    int r = S.Rng.Next(4);
                    h.NextBattleLuck += r > 0 ? r : h.HasPerk(FortunateAdventurerPerk) ? 1 : -1;
                }, untilBattle: true);
                break;
            case "BUILDING_FONTAIN_OF_YOUTH":
                OncePerHero(h, o, () => { h.NextBattleMorale += 1; h.MovePoints += adv.Int("VisitFountainOfYouthMovementBonus", 400); }, untilBattle: true);
                break;
            case "BUILDING_OASIS":
                OncePerHero(h, o, () => { h.NextBattleMorale += 1; h.MovePoints += adv.Int("VisitOasisMovementBonus", 800); }, untilBattle: true);
                break;
            case "BUILDING_RALLY_FLAG":
                OncePerHero(h, o, () => { h.NextBattleMorale += 1; h.NextBattleLuck += 1; h.MovePoints += adv.Int("VisitRallyFlagMovementBonus", 400); }, untilBattle: true);
                break;
            case "BUILDING_STABLES":
                // 00b02740 case 0xf: the hero's stables flag (vcall 0x210 / 0x214, hero +0x18c; cleared by the hero's
                // new-week handler 00b50880) set → [3]. Otherwise set it, movement + VisitStablesMovementBonus now
                // (RPGStats +0x7c), [2]; while it is set the maximum land movement has ForWeekStablesMaxLandMovementBonus
                // (+0x80, 00b4dd40).
                if (h.StablesThisWeek) { Emit(new ObjectVisited(h.Id, o.Index, "msg:3")); break; }
                h.StablesThisWeek = true;
                h.MovePoints += adv.Int("VisitStablesMovementBonus", 600);
                Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
                break;
            case "BUILDING_TEMPLE":
                OncePerHero(h, o, () => h.NextBattleMorale += S.DayOfWeek == 7 ? 2 : 1, untilBattle: true);
                break;
            case "BUILDING_IDOL_OF_FORTUNE":
                OncePerHero(h, o, () =>
                {
                    int d = S.DayOfWeek;
                    if (d is 1 or 3 or 5 or 7) h.NextBattleLuck += 1;
                    if (d is 2 or 4 or 6 or 7) h.NextBattleMorale += 1;
                }, untilBattle: true);
                break;
            case "BUILDING_LAKE_OF_SCARLET_SWAN":
                OncePerHero(h, o, () => { h.NextBattleLuck += 2; h.MovePoints = 0; }, untilBattle: true);
                break;
            case "BUILDING_SANCTUARY":
                VisitSanctuary(h, o);
                break;

            // Mana.
            case "BUILDING_MAGIC_WELL":
            {
                // Case 0x1c: one drink per hero per day from any well (vcall 0x208 / 0x20c, hero +0x174, cleared by the
                // new-day handler 00b50470): set → [3]; max mana (vcall 0x12c) − mana < 1 → [4]; otherwise mana = max
                // (vcall 0x128) with an ICON_MANA flyoff. [3] / [4] are flyoffs too (00ce14d0 → 009c90e0, no icon).
                int max = MaxMana(h);
                if (h.DrankFromWellToday) Emit(new ObjectVisited(h.Id, o.Index, "fly:3"));
                else if (max - h.Mana < 1) Emit(new ObjectVisited(h.Id, o.Index, "fly:4"));
                else { int gain = max - h.Mana; h.Mana = max; h.DrankFromWellToday = true; Emit(new ObjectVisited(h.Id, o.Index, $"mana:{gain}")); }
                break;
            }
            case "BUILDING_MAGIC_SPRING":
            {
                // Case 0x14: one hero per week per spring (the object's weekly flag +0xe8, cleared by its
                // IAdvMapWeeklyUpdate 009ce1e0): set → [4]; 2 · max mana − mana < 1 → [3]; otherwise the flag, mana =
                // 2 · max (vcall 0x128) with an ICON_MANA flyoff; [3] / [4] fly (009c90e0). The visitor's player gets
                // the week mark (player vf 0x108, see WeekMark) with the drink and when he finds the spring used
                // (vf 0x104 false → 0x108), not when the hero's mana is already full.
                int twice = 2 * MaxMana(h);
                if (os.LastVisitWeek == S.Week) { os.VisitedBy.Add(h.Owner); Emit(new ObjectVisited(h.Id, o.Index, "fly:4")); }
                else if (twice - h.Mana < 1) Emit(new ObjectVisited(h.Id, o.Index, "fly:3"));
                else { int gain = twice - h.Mana; WeekMark(os, h.Owner); h.Mana = twice; Emit(new ObjectVisited(h.Id, o.Index, $"mana:{gain}")); }
                break;
            }

            // Weekly income buildings (per object).
            // 00b02740 cases 9 / 8 / 0x44: a weekly flag on the object ([3] while set); amounts through Fortunate
            // Adventurer (vcall 0x178).
            case "BUILDING_WINDMILL":
                // Resource rand(1..5) (ore, mercury, crystal, sulfur, gems), rand(3..6) of it.
                Weekly(o, os, () => GiveOne(p, S.Rng.Range(1, 5), FortunateAdventurer(h, S.Rng.Range(3, 6))), p.Index);
                break;
            case "BUILDING_WATER_WHEEL":
                // 500 gold in the first week of the first month (FUN_005d6990 / 0058bce0), else 1000.
                Weekly(o, os, () => GiveOne(p, Purse.Gold, FortunateAdventurer(h, S.Week == 1 ? 500 : 1000)), p.Index);
                break;
            case "BUILDING_MYSTICAL_GARDEN":
                // rand(1..2): 1 → 500 gold, else 5 gems.
                Weekly(o, os, () =>
                {
                    if (S.Rng.Range(1, 2) == 1) GiveOne(p, Purse.Gold, FortunateAdventurer(h, 500));
                    else GiveOne(p, Purse.Gem, FortunateAdventurer(h, 5));
                }, p.Index);
                break;

            // One-off loot.
            // One-off loot (00b02740 cases 10 / 0xd / 0xe): a looted flag on the object, which stays; once set every
            // visit shows [3]. Rolls on world streams with inclusive bounds (FUN_008e7840). Every visit also records the
            // object in the hero's player's visited set (player vf 0x100 = 004fdd50, set +0x84; the looted path only when
            // vf 0xfc = 004fd1c0 says it is not there yet), which the tooltip marker reads (00b01470).
            case "BUILDING_LEAN_TO":
                p.VisitedObjects.Add(o.Index);
                if (Looted(h, o, os)) break;
                // Resource 0..5 (wood … gems), 1..4 of it, through Fortunate Adventurer (vcall 0x178); then [2].
                GiveOne(p, S.Rng.Range(0, 5), FortunateAdventurer(h, S.Rng.Range(1, 4)));
                Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
                break;
            case "BUILDING_WAGON":
            {
                p.VisitedObjects.Add(o.Index);
                if (Looted(h, o, os)) break;
                // r 1..10: 1 → [3]; 2..5 → resource 0..5, 2..5 of it (vcall 0x178), [2]; 6..10 → an artifact.
                int r = S.Rng.Range(1, 10);
                if (r <= 1) Emit(new ObjectVisited(h.Id, o.Index, "msg:3"));
                else if (r <= 5)
                {
                    GiveOne(p, S.Rng.Range(0, 5), FortunateAdventurer(h, S.Rng.Range(2, 5)));
                    Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
                }
                // 00b03eb3: FUN_00afa990 with class 0 → the generator's minor artifacts (0, 0).
                else if (GenerateArtifact(0, 0) is { } wa) GiveArtifact(h, wa);
                break;
            }
            case "BUILDING_SKELETON":
                p.VisitedObjects.Add(o.Index);
                if (Looted(h, o, os)) break;
                // r 1..10: up to 8 → [3]; 9..10 → an artifact (00b04113: FUN_00afa7a0 with classes 0..1, minor or major).
                if (S.Rng.Range(1, 10) <= 8) Emit(new ObjectVisited(h.Id, o.Index, "msg:3"));
                else if (GenerateArtifact(0, 1) is { } sa) GiveArtifact(h, sa);
                break;
            case "BUILDING_TOMB_OF_THE_WARRIOR":
            {
                // Case 0x67: morale −3 until the next battle (00af9a10, keyed on the object through vcall 0x1fc) unless
                // already applied since the last battle. Looted (object +0xe9): [3] with the penalty, else [4]. Not
                // looted: the penalty, then an artifact (00afa990 → 00afa7a0) shown with [2]; the tomb stays unlooted
                // only when the hero cannot take it (00afa610 result 1).
                // 00b05d3e: FUN_00afa990 with class 1 → a major artifact from the generator (1, 1).
                p.VisitedObjects.Add(o.Index); // every path ends at 00b05bf0: player vf 0x100
                bool penalty = h.VisitedSinceBattle.Add(o.Index);
                if (penalty) h.NextBattleMorale -= 3;
                if (os.TimesLooted > 0) { Emit(new ObjectVisited(h.Id, o.Index, penalty ? "msg:3" : "msg:4")); break; }
                os.TimesLooted++;
                if (GenerateArtifact(1, 1) is { } ta) { Emit(new ObjectVisited(h.Id, o.Index, "msg:2")); GiveArtifact(h, ta); }
                break;
            }
            case "BUILDING_SIRENS":
                Sirens(h, o);
                break;

            // Exploration.
            case "BUILDING_REDWOORD_OBSERVATORY":
                // Case 0x20: radius 30 around the observatory's own position (object vcall 0xa4 → 0098f4e0), then [2].
                RevealShared(p, o.Pos, 30); // 00b04bf9: 0098f4e0 mode 1, the allies too
                Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
                break;
            case "BUILDING_HUT_OF_MAGI":
                HutOfMagi(h, p, o);
                break;
            case "BUILDING_LIGHTHOUSE":
            {
                // 00bca4f0 (type 0x1a): not yet the visitor's → owners' counts ∓1 (player vf 0x12c), the capture, and
                // messagesFileRef[2] flies (00ce14d0(2) → 009c90e0); an own lighthouse shows nothing.
                bool lighthouseCaptured = os.Owner != p.Index;
                Capture(o, os, p);
                if (lighthouseCaptured) Emit(new ObjectVisited(h.Id, o.Index, "fly:2"));
                break;
            }
            case DenOfThieves:
            {
                // 00bca4f0: a den not yet the visitor's changes owner (dens owned, player vfunc 0x134 ∓1) and shows
                // messagesFileRef[2]; every visit then opens the thieves' guild (00b04c72: dens owned + 1).
                bool denCaptured = os.Owner != p.Index;
                Capture(o, os, p);
                Emit(new ObjectVisited(h.Id, o.Index, denCaptured ? type + ":captured" : type));
                break;
            }

            case "BUILDING_WITCH_HUT":
                VisitWitchHut(h, p, o, os);
                break;
            case "BUILDING_TREE_OF_KNOWLEDGE":
                VisitTreeOfKnowledge(h, o);
                break;
            case "BUILDING_OBELISK":
                VisitObelisk(h, p, o);
                break;

            // Teleports.
            case "BUILDING_SUBTERRA_GATE":
            case "BUILDING_MONOLITH_ONE_WAY_ENTRANCE":
            case "BUILDING_MONOLITH_ONE_WAY_EXIT":
            case "BUILDING_MONOLITH_TWO_WAY":
            case "BUILDING_WHIRLPOOL":
                Teleport(h, o);
                break;

            default:
                // Markets, taverns, factories, witch huts, Sylanna's ancients, Memory Mentors, altars…:
                // interactive screens driven by the client (TODO: dedicated commands).
                Emit(new ObjectVisited(h.Id, o.Index, type));
                break;
        }
    }

    /// <summary>FUN_00b01980: the attribute raises of DefaultStats RaiseAttributesBuildings for a building type.</summary>
    void RaiseAttributes(HeroState h, string type)
    {
        var item = Core.Stats.Node("RaiseAttributesBuildings")?.Elements("Item").FirstOrDefault(i => i.Element("BuildingType")?.Value.Trim() == type);
        foreach (var a in item?.Element("Attributes")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
        {
            int v = a.Int("Value");
            switch (a.Element("HeroAttribute")?.Value.Trim())
            {
                case "HERO_ATTRIB_OFFENCE": AddStat(h, "Attack", v); break;
                case "HERO_ATTRIB_DEFENCE": AddStat(h, "Defence", v); break;
                case "HERO_ATTRIB_SPELLPOWER": AddStat(h, "SpellPower", v); break;
                case "HERO_ATTRIB_KNOWLEDGE": AddStat(h, "Knowledge", v); break;
            }
        }
    }

    void OncePerHero(HeroState h, MapObject o, Action effect, bool untilBattle = false)
    {
        var set = untilBattle ? h.VisitedSinceBattle : h.VisitedOnce;
        if (!set.Add(o.Index)) { Emit(new Message("already_visited", "Already visited.")); return; }
        effect();
        Emit(new ObjectVisited(h.Id, o.Index, o.Shared.Type));
    }

    /// <summary>
    /// The next-battle bonus buildings (exe 00af9a10 / 00af9ba0 / 00af9d30 / 00af9e80): once per hero until the next battle
    /// (hero vfunc 0x1fc on the object), the fields (index into luck, morale, attack, defence, hit points %, initiative,
    /// speed) are added (vfunc 0x200); each changed field gets a flyoff. A repeat visit shows messagesFileRef[3]
    /// (00ce14d0(3) → 009c90e0).
    /// </summary>
    void BattleBonusVisit(HeroState h, MapObject o, params (int Field, int Amount)[] bonus)
    {
        if (!h.VisitedSinceBattle.Add(o.Index)) { Emit(new ObjectVisited(h.Id, o.Index, "battlebonus:again")); return; }
        foreach (var (field, amount) in bonus)
            switch (field)
            {
                case 0: h.NextBattleLuck += amount; break;
                case 1: h.NextBattleMorale += amount; break;
                case 2: h.NextBattleAttack += amount; break;
                case 3: h.NextBattleDefence += amount; break;
                case 4: h.NextBattleHitPoints += amount; break;
                case 5: h.NextBattleInitiative += amount; break;
                case 6: h.NextBattleSpeed += amount; break;
            }
        Emit(new ObjectVisited(h.Id, o.Index, "battlebonus:" + string.Join(",", bonus.Select(b => $"{b.Field}={b.Amount}"))));
    }

    void Weekly(MapObject o, ObjState os, Action effect, int player = -1)
    {
        if (os.LastVisitWeek == S.Week) { Emit(new Message("already_visited_week", "Come back next week.")); return; }
        WeekMark(os, player);
        effect();
        Emit(new ObjectVisited(-1, o.Index, o.Shared.Type));
    }

    /// <summary>
    /// Sets the object's weekly flag (+0xe8) and the visiting player's mark for it: 00b02740 cases 8, 9, 0x14 and 0x44
    /// (water wheel, windmill, spring, garden) call player vf 0x108 = 004fdd80, which adds the object to the player's
    /// set +0xa4 (007177f0); the building tooltip asks vf 0x104 = 004fd200 for it. The set is emptied by the player's
    /// vf 0x214 = 004fbe90 (→ vf 0x10c = 004fde80 → 007c39d0), called per player only by the new week 00993cd0 (009949d0
    /// when day % 7 == 0; a bought mid-week week runs 00993bf0(0) alone) and the world start 00997f60.
    /// Kept in <see cref="ObjState.VisitedBy"/>, valid while the flag is of this week.
    /// </summary>
    void WeekMark(ObjState os, int player)
    {
        if (os.LastVisitWeek != S.Week) os.VisitedBy.Clear();
        os.LastVisitWeek = S.Week;
        if (player >= 0) os.VisitedBy.Add(player);
    }

    /// <summary>The loot sites' looted flag (object +0xe9): set on the first visit; afterwards the visit shows [3].</summary>
    bool Looted(HeroState h, MapObject o, ObjState os)
    {
        if (os.TimesLooted > 0) { Emit(new ObjectVisited(h.Id, o.Index, "msg:3")); return true; }
        os.TimesLooted++;
        return false;
    }

    // ------------------------------------------------------------------ sanctuary

    /// <summary>The live hero a Sanctuary holds (CAdvMapSanctuary +0xd8; "null or dead" counts as empty).</summary>
    public HeroState? SanctuaryHolds(int obj) => S.Heroes.Find(x => x.Alive && x.InSanctuary == obj);

    /// <summary>
    /// Sanctuary visit (00b4a150): empty (no live hero held) → CEnterSanctuaryDialogLogEntry (00b4a480; 005a5d90 shows
    /// the related text T_ENTER_SANCTUARY_CONFIMRATION in a yes / no box 00679150(1, 0, …) with id 0xb928cb02); another
    /// hero inside → messagesFileRef[3] (occupied.txt) as a flyoff (00ce14d0(…, 3) → 009c90e0); the held hero himself →
    /// nothing. Yes (0xb928cb02 → 005a5b72 → 006055b0) sends CHeroEnterHeroHolderCmd (vtable 00e0e2dc, execute 0042ba10:
    /// a hero in no holder yet → the object's holder (IAdvMapObject vf 0x54, the garrison's and the sanctuary's only) vf 4
    /// = 00b49ee0, see <see cref="EnterSanctuary"/>); No does nothing.
    /// </summary>
    void VisitSanctuary(HeroState h, MapObject o)
    {
        var held = SanctuaryHolds(o.Index);
        if (held == null) { Offer(h, o, "sanctuary"); return; }
        if (held.Id != h.Id) Emit(new ObjectVisited(h.Id, o.Index, "fly:3"));
    }

    /// <summary>
    /// 00b49ee0 (holder vf 4): refused while a live hero is inside; the hero is placed on the sanctuary's spot (vf 0x18 =
    /// 00b49d90: its position plus the first active cell), hidden (vf 0x8c(the player's vf 0x9c(0))), held (+0xd8, hero
    /// vf 0x21c(sanctuary)) and his movement set to 0 (vf 0x100(0)).
    /// </summary>
    void EnterSanctuary(HeroState h, int obj)
    {
        if (h.InSanctuary != null || SanctuaryHolds(obj) != null) return;
        if (h.InTown != -1 && h.Garrisoned) return; // 0042ba10: a hero already held (vf 0x218) is refused
        var spot = O(obj).FirstActiveTile;
        if (spot != h.Pos) { var from = h.Pos; h.Pos = spot; Emit(new HeroMoved(h.Id, new[] { from, spot }, h.MovePoints)); }
        h.InSanctuary = obj;
        h.MovePoints = 0;
        Emit(new ObjectVisited(h.Id, obj, "sanctuary:enter"));
    }

    /// <summary>
    /// 00b4a070 (holder vf 8): shows the hero again (vf 0x8c(vf 0x9c(1))) and clears hero vf 0x21c and +0xd8. Called by
    /// the hero's position handler (CAdvMapHero vf 0x30 = 008dde10, from the walker's step and every placement) when the
    /// new position is not the sanctuary's spot.
    /// </summary>
    void LeaveSanctuaryIfMoved(HeroState h)
    {
        if (h.InSanctuary is not { } obj || O(obj).FirstActiveTile == h.Pos) return;
        h.InSanctuary = null;
        Emit(new ObjectVisited(h.Id, obj, "sanctuary:leave"));
    }

    void Offer(HeroState h, MapObject o, string kind)
    {
        S.Choice = new PendingChoice { Kind = kind, Hero = h.Id, Object = o.Index };
        Emit(new ChoiceOffered(kind, h.Id, o.Index, 0, 0));
    }

    /// <summary>
    /// Sirens (00b02740 case 0x3d): once per hero (vcall 0x1f4) else [3]. Every stack of more than one creature loses
    /// (count · 30 + 50) / 100 (00b05761, FUN_004bad00); the experience is the creatures lost × the hit points with the
    /// hero's bonuses (FUN_004bc470). None → [3] and the hero is not marked; otherwise the experience through +0x198
    /// (no modifiers), the mark (vcall 0x1f8) and [2]. [3] is a flyoff (00ce14d0(3) → 009c90e0, "fly:3"); [2] is a
    /// CDialogMsgBoxEntry (00456250: empty header, the text, a picture, no value) shown as a message box ("msg:2").
    /// </summary>
    void Sirens(HeroState h, MapObject o)
    {
        if (h.VisitedOnce.Contains(o.Index)) { Emit(new ObjectVisited(h.Id, o.Index, "fly:3")); return; }
        long exp = 0;
        foreach (var s in h.Army.Live().ToList())
        {
            if (s.Count <= 1) continue;
            int killed = Math.Min(s.Count, (s.Count * 30 + 50) / 100);
            s.Count -= killed;
            exp += (long)killed * CreatureHitPoints(h, s.Creature);
        }
        if (exp < 1) { Emit(new ObjectVisited(h.Id, o.Index, "fly:3")); return; }
        Emit(new ArmyChanged(h.Id, -1));
        GainExperience(h, exp, modifiersApplied: true);
        h.VisitedOnce.Add(o.Index);
        Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
    }

    /// <summary>
    /// Hut of Magi (00b02740 case 0x21): the eyes are the buildings of type 0x22 (BUILDING_EYE_OF_MAGI) in the hut's
    /// group (player vfunc 0x40 → vfunc 8(0x22, hut +0x9c GroupID)); radius 10 is revealed around each (0098f4e0).
    /// For a human player (world vfunc 0x138 false, player vfunc 0x190 = 004fb8c0: human, debug byte 00fd5c9c clear) the eye tiles go into a CEventShowMapAreas
    /// (009c8e20 → 00c5c5e0) and the client tours them (<see cref="MissionCameraTour"/>). No text.
    /// </summary>
    void HutOfMagi(HeroState h, PlayerState p, MapObject o)
    {
        var group = o.Props.GetValueOrDefault("GroupID", "0");
        var eyes = Map.Objects.Where(e => e.Shared.Type == "BUILDING_EYE_OF_MAGI" && !S.Obj(e.Index).Removed
            && e.Props.GetValueOrDefault("GroupID", "0") == group).OrderBy(e => e.Index).ToList();
        // 00b034c3: 0098f4e0 mode 1 for an AI (player vf 0x18c = 004fb8a0: not human, or the debug flag 00fd5c9c), mode 2
        // (the allies only) for a human, whose own fog opens at each tour stop (00c5fb50, mode 0); the same circles.
        foreach (var eye in eyes) RevealShared(p, eye.Pos, 10);
        if (p.Human && eyes.Count > 0)
            Emit(new ObjectVisited(h.Id, o.Index, "magi_tour:" + string.Join(";", eyes.Select(e => $"{e.Pos.X},{e.Pos.Y},{e.Pos.Floor}"))));
    }

    /// <summary>
    /// Teleports (exe CAdvMapTeleport visit 00c24dc0 → 00c252f0; exits FUN_00afabe0 / 00afadd0): the exits are the
    /// buildings of the group (building +0x9c, GroupID) of the same type — one-way entrance → one-way exits — less the
    /// entrance itself; one is drawn at random (rng % count). No exit, or the drawn exit's entrance tile not free
    /// (FUN_00ceca20 → 00ce9ed0), shows messagesFileRef[2]; the whirlpool (00c250d0) goes without that check.
    /// A one-way exit shows its [2]. 00ce9ed0 lets a live hero on the exit's entrance cell pass; 00c24a70 then
    /// has the visitor attack him when he is an enemy (IAdvMapMovable vf 0x74, from the entrance), and shows [3]
    /// (BlockedExit) for an own or allied hero.
    /// </summary>
    void Teleport(HeroState h, MapObject o)
    {
        if (o.Shared.Type == "BUILDING_MONOLITH_ONE_WAY_EXIT") { Emit(new ObjectVisited(h.Id, o.Index, "msg:2")); return; }
        var group = o.Props.GetValueOrDefault("GroupID", "0");
        var exitType = o.Shared.Type switch
        {
            "BUILDING_MONOLITH_ONE_WAY_ENTRANCE" => "BUILDING_MONOLITH_ONE_WAY_EXIT",
            _ => o.Shared.Type,
        };
        var exits = Map.Objects.Where(e => e.Index != o.Index && !S.Obj(e.Index).Removed && e.Shared.Type == exitType && e.Props.GetValueOrDefault("GroupID", "0") == group)
            .OrderBy(e => e.Index).ToList();
        bool whirlpool = o.Shared.Type == "BUILDING_WHIRLPOOL";
        if (exits.Count == 0)
        {
            if (!whirlpool) Emit(new ObjectVisited(h.Id, o.Index, "msg:2"));
            return;
        }
        var dest = exits[S.Rng.Next(exits.Count)];
        var to = dest.ActiveTiles.FirstOrDefault(dest.Pos);
        if (!whirlpool && HeroAt(to, h.Id) is { } there)
        {
            // 00c24a70: an enemy (00a85030: not of the visitor's team) is attacked, else [3].
            if (Allied(h.Owner, there.Owner)) Emit(new ObjectVisited(h.Id, o.Index, "msg:3"));
            else MeetHero(h, there);
            return;
        }
        // 00c24a70, a monster on the exit's cell (the thing's vf 0x1c, its interactive part vf 0x28 → vf 0): the teleport
        // is held back on the hero (movable vf 0x80 = 008d9da0: only when none is held) and he interacts with the
        // monster from where he is (vf 0x74) — the join / flee offer or the fight. It runs when he wins a battle (the
        // winner's part of the battle end, 00af3670 ← 00af6680) or the monsters join (CRemoveJoinMonsterCmd 0042c0f0):
        // both ask movable vf 0x7c (008e43f0, the held flag) and call vf 0x84 (008d9df0 → the placement vf 0x70).
        // Letting them flee (CMonsterFleeCmd 0042ad40) runs nothing, and no caller of the drop (vf 0x88 = 008d9e40)
        // exists in the exe's virtual calls: the teleport stays held and runs after the hero's next won battle.
        // It is held back only while fewer than two guard zones cover the exit (00ceacb0, <see cref="GuardZonesOver"/>);
        // with more the hero just meets the monster (taken so: the branch asks the monster's interactive vf 0x18 and vf 0).
        if (!whirlpool && MonsterAt(to) is { } monster)
        {
            if (GuardZonesOver(to, h) < 2) h.PendingTeleport ??= new PendingTeleport { From = o.ActiveTiles.FirstOrDefault(o.Pos), To = to };
            StartNeutralEncounter(h, monster);
            return;
        }
        if (whirlpool) ApplyWhirlpoolLoss(h);
        PlaceTeleported(h, o.ActiveTiles.FirstOrDefault(o.Pos), to);
    }

    /// <summary>
    /// 00ceacb0(cell, world, the mover, his player): how many things of the cell's floor list (floor vf 0x38) other than
    /// the mover and not his player's (vf 0x100) hold the cell in their zone (00c27e60) — the zones of
    /// <see cref="GuardAt"/>: neutral stacks, other players' heroes, a guarding garrison.
    /// </summary>
    int GuardZonesOver(Tile t, HeroState mover)
    {
        int n = 0;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (MonsterAt(t.Offset(dx, dy)) is { } m && InGuardZone(m.Pos, 1, t)) n++;
        foreach (var o in S.Heroes)
            if (OnMap(o) && o.Id != mover.Id && o.Owner != mover.Owner && InGuardZone(o.Pos, HeroGuardRadius(o, mover.Owner), t)) n++;
        if (GarrisonGuard(t, mover.Owner) != null) n++;
        return n;
    }

    /// <summary>The teleport's placement (movable vf 0x70 = 008e1320, the "teleported" event).</summary>
    void PlaceTeleported(HeroState h, Tile from, Tile to)
    {
        h.Pos = to;
        HolderStep(h);
        SyncBoat(h);
        Emit(new HeroMoved(h.Id, new[] { from, to }, h.MovePoints));
        RevealAround(h);
    }

    /// <summary>Movable vf 0x84 (008d9df0): runs the held teleport, if any, with the stored arguments.</summary>
    void ApplyPendingTeleport(HeroState h)
    {
        if (h.PendingTeleport is not { } pt || !h.Alive) return;
        h.PendingTeleport = null;
        PlaceTeleported(h, pt.From, pt.To);
    }

    /// <summary>
    /// Prison (CAdvMapPrison visit 00455860). No prisoner (+0x30) → [2] in a box (CDialogMsgBoxEntry); the player
    /// cannot take another hero (player vfunc 0xb4 = 004fbce0: heroes &lt; 0098de60, 8 by default) → [3] in a box;
    /// no exit tile (00cec8e0) → the RPGRoot ADVENTURE_HERO_CANT_EXIT_BUILDING flyoff; otherwise the prisoner
    /// joins (world vfunc 0x18, failing → [3]; then player vf 0xb8 = 004ff8b0 → 004fea50, which checks objective
    /// slot 2 — kinds 6 / 14 / 16 with the hero), the prison's hero is cleared and the hero is placed on the exit
    /// tile (008e36c0). No text is shown on success and the prison stays on the map (its next visit says [2]);
    /// [4] (NoExit.txt) is not used by this function.
    /// </summary>
    void FreePrisoner(HeroState h, MapObject o)
    {
        var os = S.Obj(o.Index);
        if ((o.Hero == null && os.PrisonerDef == null) || os.PrisonerFreed) { Emit(new ObjectVisited(h.Id, o.Index, "prison:empty")); return; }
        if (S.Heroes.Count(x => x.Alive && x.Owner == h.Owner) >= (Player(h.Owner) is { } hp ? MaxHeroesFor(hp) : MaxHeroesPerPlayer)) { Emit(new ObjectVisited(h.Id, o.Index, "prison:full")); return; }
        if (PrisonExitTile(h, o) is not { } exit) { Emit(new ObjectVisited(h.Id, o.Index, "prison:noexit")); return; }
        HeroState freed;
        // The prisoner built at the game start (SetupHeroes; a save from before that has none: built now).
        if (o.Hero != null && S.Heroes.Find(x => !x.Alive && x.Owner < 0 && x.Retreat == 0 && x.DefId == (o.Hero.Shared?.Id ?? "")) is { } held)
        {
            held.Alive = true;
            held.Owner = h.Owner;
            held.Pos = exit;
            held.MaxMovePoints = ComputeMaxMovePoints(held);
            held.MovePoints = held.MaxMovePoints;
            RejoinHeroList(held);
            S.HeroPool.Remove(held.DefId);
            os.PrisonerFreed = true;
            ObjEventHeroJoined(held);   // player vf 0xb8 = 004ff8b0 → 004fea50: checker slot 2
            Emit(new HeroHired(held.Id, held.DefId, -1));
            return;
        }
        if (o.Hero != null) freed = HeroFromInstance(o.Hero, h.Owner, exit);
        else
        {
            // A RandomHero prisoner: the pool hero drawn at the game start with the army he was given then.
            freed = HeroFromDef(Heroes[os.PrisonerDef!], h.Owner, exit);
            SetUpHeroBook(freed);
            for (int i = 0; i < freed.Army.Length; i++)
                freed.Army[i] = os.PrisonerArmy?.ElementAtOrDefault(i) is { } st ? new Stack(st.Creature, st.Count) : null;
        }
        freed.Pos = exit;
        freed.MaxMovePoints = ComputeMaxMovePoints(freed);
        S.Heroes.Add(freed);
        S.HeroPool.Remove(freed.DefId);
        os.PrisonerFreed = true;
        ObjEventHeroJoined(freed);   // player vf 0xb8 = 004ff8b0 → 004fea50: checker slot 2
        Emit(new HeroHired(freed.Id, freed.DefId, -1));
    }

    /// <summary>
    /// The prison's exit (00cec8e0 → 00cec660): around each of the prison's active cells (vf 0xb8, at its position vf
    /// 0xa4) the 8 neighbours in the table order of 00f7ce34 / 00f7ce54 — (0, −1), (1, 0), (0, 1), (−1, 0), (−1, −1),
    /// (1, −1), (1, 1), (−1, 1) — each once; a cell counts when it is passable (00ce9ed0) and no object stands on it
    /// (00cea350 / 00cea010 / 00ceab70 find none); the chosen one is nearest the visitor (squared distance, x / y only),
    /// the first on a tie. TODO(exe): 00ce9ed0's passability is ours (in bounds, not blocked, not water).
    /// </summary>
    Tile? PrisonExitTile(HeroState h, MapObject o)
    {
        int[] dx = { 0, 1, 0, -1, -1, 1, 1, -1 }, dy = { -1, 0, 1, 0, -1, -1, 1, 1 };
        var seen = new HashSet<Tile>();
        Tile? best = null;
        int bestD = 0;
        foreach (var a in o.ActiveTiles.DefaultIfEmpty(o.Pos))
            for (int i = 0; i < 8; i++)
            {
                var n = a.Offset(dx[i], dy[i]);
                if (!seen.Add(n)) continue;
                var f = Map.Floor(n.Floor);
                if (f == null || !f.InBounds(n.X, n.Y) || f.IsBlocked(n.X, n.Y) || f.IsWater(n.X, n.Y) || HeroAt(n) != null || ObjectsAt(n).Any()) continue;
                int d = (n.X - h.Pos.X) * (n.X - h.Pos.X) + (n.Y - h.Pos.Y) * (n.Y - h.Pos.Y);
                if (best == null || d < bestD) (best, bestD) = (n, d);
            }
        return best;
    }

    Tile? FreeTileNear(Tile t)
    {
        foreach (var (dx, dy) in Dirs)
        {
            var n = t.Offset(dx, dy);
            var f = Map.Floor(n.Floor);
            if (f != null && f.InBounds(n.X, n.Y) && !f.IsBlocked(n.X, n.Y) && !f.IsWater(n.X, n.Y) && HeroAt(n) == null && !ObjectsAt(n).Any())
                return n;
        }
        return null;
    }

    // ------------------------------------------------------------------ banks

    void VisitBank(HeroState h, PlayerState p, MapObject o, ObjState os, string bankId)
    {
        var bank = Db.Banks[bankId];
        if (os.Guards.Count == 0)
        {
            if (os.RechargeDay > S.Day || (bank.RechargesCount == 0 && os.TimesLooted > 0))
            {
                // Looting an empty site costs morale/luck (BankXxx/Luck|MoraleLossOnEmpty) with messagesFileRef[3]
                // "SearchedEmpty"; a SearchDialog 1 bank asks its search question first (009ccce0).
                if (bank.SearchDialog == 1) Offer(h, o, "bank_search");
                else BankSearchedEmpty(h, o, bank);
                return;
            }
            RollBank(o, bankId);
            if (os.Guards.Count > 0) OfferBank(h, o, os, bank);
        }
    }

    /// <summary>
    /// The creature bank visit 009ccce0 by the bank record's SearchDialog (+0x20). 1: CSearchGuardedDialogLogEntry
    /// (009cdc10; 005a5d90 type 8: a question box titled with the bank's name, text messagesFileRef[2]) whether or not
    /// guards are there — the entry carries the empty flag (+0x28), and an empty bank's morale / luck loss comes only
    /// with the answer. 2: with guards the question RPGRoot ADVENTURE_DO_YOU_WANT_TO_FIGHT_GUARDS (entry 009a7980, type
    /// 6); empty → the [3] box and the loss at once. 0: the fight at once (00b0f550); empty as 2.
    /// </summary>
    void OfferBank(HeroState h, MapObject o, ObjState os, BankDef? bank)
    {
        switch (bank?.SearchDialog ?? 1)
        {
            case 1: Offer(h, o, "bank_search"); break;
            case 2: Offer(h, o, "fight_guards"); break;
            default:
                if (!Refused(h, -1, o.Index))
                    StartBattle(h, -1, o.Index, h.Pos, os.Guards.Select(g => new Stack(g.Creature, g.Count)).ToList(), siege: false);
                break;
        }
    }

    /// <summary>An empty bank searched: the morale / luck loss (bank record +0x18 / +0x1c, 00af9a10) and [3] SearchedEmpty.</summary>
    void BankSearchedEmpty(HeroState h, MapObject o, BankDef bank)
    {
        h.NextBattleMorale -= bank.MoraleLossOnEmpty;
        h.NextBattleLuck -= bank.LuckLossOnEmpty;
        Emit(new ObjectVisited(h.Id, o.Index, "bank:empty"));
    }

    /// <summary>
    /// Reward after defeating a bank's guards, FUN_009cd2a0: the 7 resources (variant +0x18 min / +0x50 max, 009d0330) each
    /// Range(max(min, 0), max(max, that)) and added at once (player vf 0xd8 / 0xdc) when any is non-zero; then the minor,
    /// major and relic counts (+0x38..+0x40 / +0x70..+0x78) rolled the same way and generated in that order (00afa610 per
    /// artifact, class 0 / 1 / 2); then the spells (<see cref="BankSpells"/>).
    /// </summary>
    void LootBank(HeroState h, MapObject o, ObjState os)
    {
        if (AdventureDb.BankFor(o.Shared.Type) is not { } bankId || !Db.Banks.TryGetValue(bankId, out var bank) || os.Variant < 0) return;
        var v = bank.Variants[Math.Min(os.Variant, bank.Variants.Count - 1)];
        var p = PlayerByIndex(h.Owner)!;
        var min = new Purse(v.Min.Money).R;
        var max = new Purse(v.Max.Money).R;
        for (int i = 0; i < 7; i++)
        {
            int lo = Math.Max(min[i], 0);
            int a = S.Rng.Range(lo, Math.Max(max[i], lo));
            if (a > 0) GiveOne(p, i, a);
        }
        void Arts(int lo, int hi, string cls)
        {
            lo = Math.Max(lo, 0);
            int n = S.Rng.Range(lo, Math.Max(lo, hi));
            for (int i = 0; i < n; i++) if (RandomArtifact(cls) is { } a) GiveArtifact(h, a);
        }
        Arts(v.Min.Minor, v.Max.Minor, "ARTF_CLASS_MINOR");
        Arts(v.Min.Major, v.Max.Major, "ARTF_CLASS_MAJOR");
        Arts(v.Min.Relic, v.Max.Relic, "ARTF_CLASS_RELIC");
        BankSpells(h, v.Min.Spells, v.Max.Spells, v.Min.SpellLevel, v.Max.SpellLevel);
        os.TimesLooted++;
        os.RechargeDay = bank.DaysForRecharge > 0 && bank.RechargesCount != 0 ? S.Day + bank.DaysForRecharge : int.MaxValue;
    }

    /// <summary>
    /// Shrine visit (CAdvMapShrine 00a80ed0; AdvMapShrineShared messagesFileRef: [2] SpellLearned, [3] AlreadyLearned,
    /// [4] SpellCantBeLearned, [5] SpellCantBeLearned2). Nothing without a spell record or for a warcry (00a345e0).
    /// Otherwise the hero's player records the shrine (player vf 0x100, the set its tooltip reads through vf 0xfc); a
    /// class-8 hero (vf 0x258, HERO_CLASS_BARBARIAN) who has not visited it (hero vf 0x1f4) is marked (vf 0x1f8) and gets
    /// circle (00a34330) × 1000 experience (vf 0x19c → 0x198), a second visit only flies FLYOFF_ALREADY_VISITED. Other
    /// heroes: a known spell (vf 0xdc) → [3] (runes: RUNE_ALREADY); can-learn (vf 0xe0, which also returns the level and
    /// mastery needed) → learned through vf 0xe8(spell, 0); else a hero below the needed level → [5] with spell / level
    /// (runes: RUNE_REQUIRE_HERO_LEVEL), else [4] with spell / skill (runes: RUNE_REQUIRE_SKILL_LEVEL).
    /// </summary>
    void VisitShrine(HeroState h, PlayerState p, MapObject o, ObjState os)
    {
        var def = os.SpellId != null ? Core.Spell(os.SpellId) : null;
        if (def == null || def.School == "MAGIC_SCHOOL_WARCRIES") { Emit(new ObjectVisited(h.Id, o.Index, "shrine")); return; }
        string spell = os.SpellId!;
        p.VisitedObjects.Add(o.Index);
        if (h.Class == "HERO_CLASS_BARBARIAN")
        {
            if (h.VisitedOnce.Add(o.Index))
            {
                Emit(new ObjectVisited(h.Id, o.Index, "shrine:experience"));
                GainExperience(h, def.Level * 1000L);
            }
            else Emit(new ObjectVisited(h.Id, o.Index, "shrine:visited"));
            return;
        }
        // The learn (00a80ed0, vf 0xe0 passed → vf 0xe8) opens no box: RPGRoot TT_SPELL_LEARNED (a rune, 00a345b0:
        // RUNE_OBTAINED) flies over the hero (009c9170, type 2) and the owner gets the spell's announcement (009c9350:
        // name, description, icon, kind 1), then the visit returns.
        bool known = KnowsSpell(h, spell);
        bool learned = !known && LearnSpell(h, spell, force: false, silent: true);
        Emit(new ObjectVisited(h.Id, o.Index, known ? "shrine:known" : learned ? "shrine:learned"
            : h.Level < def.RequiredHeroLevel ? "shrine:level" : "shrine:cant"));
        if (learned) Emit(new SpellAwarded(h.Id, spell) { Fly = def.School == "MAGIC_SCHOOL_RUNIC" ? "RUNE_OBTAINED" : "TT_SPELL_LEARNED" });
    }

    /// <summary>
    /// The bank's spells in its victory reward FUN_009cd2a0 (009cd6df..009cda2e), after the artifacts: count n = roll
    /// (max(RandomSpellsCount min, 0) .. max of both) (variant +0x44 / +0x7c), circles lo = min RandomSpellsLevel and
    /// hi = max (+0x48 / +0x80), each clamped to 1..5. A class-8 hero (vf 0x258, HERO_CLASS_BARBARIAN) gets hi · n · 1000
    /// experience instead (vf 0x19c → 0x198, through the modifiers). Otherwise per spell: from circle hi down to lo, the
    /// first circle whose pool spells (manager slot 0x10(circle, 8): every non-adventure school) hold some the hero does
    /// not know (vf 0xdc) gives one of them at random (roll 0..count − 1), learned through vf 0xe8(spell, 0) (no source;
    /// 00b545a0's FUN_00b4b810 refusal applies) with TT_SPELL_LEARNED; none in lo..hi → that spell is lost.
    /// </summary>
    public void BankSpells(HeroState h, int minCount, int maxCount, int minLevel, int maxLevel)
    {
        int lo0 = Math.Max(minCount, 0);
        int n = S.Rng.Range(lo0, Math.Max(maxCount, lo0));
        int lo = Math.Clamp(minLevel, 1, 5), hi = Math.Clamp(maxLevel, 1, 5);
        if (h.Class == "HERO_CLASS_BARBARIAN")
        {
            GainExperience(h, (long)hi * n * 1000);
            return;
        }
        for (int i = 0; i < n; i++)
            for (int c = hi; c >= lo; c--)
            {
                var cand = SpellsOf(c, SchoolNone).Where(sp => !KnowsSpell(h, sp)).ToList();
                if (cand.Count == 0) continue;
                var sp = cand[S.Rng.Range(0, cand.Count - 1)];
                if (SpellFitsRage(h, sp)) LearnSpell(h, sp, force: true, silent: true);
                // 009cd970..009cd9de, straight after the learn whatever it did: the player's announcement (009c9350)
                // with RPGRoot TT_SPELL_LEARNED as the text, the spell's name (00a34d00) as the tooltip, its icon, kind 1.
                Emit(new SpellAwarded(h.Id, sp) { Bank = true });
                break;
            }
    }

    // ------------------------------------------------------------------ hero gains

    void AddStat(HeroState h, string stat, int delta)
    {
        switch (stat)
        {
            case "Attack": h.Attack += delta; break;
            case "Defence": h.Defence += delta; break;
            case "SpellPower": h.SpellPower += delta; break;
            case "Knowledge": h.Knowledge += delta; break;
        }
        Emit(new HeroStatChanged(h.Id, stat, delta));
    }

    /// <summary>Gives the hero an artifact (hero vf 0x84 = 00b4b610): worn at the first empty paper-doll position of its
    /// slot type (vf 0xa0(…, 0) → vf 0x8c), else carried (vf 0x88, the bag's 00ca8360); a wand / scroll / Rune of Flame
    /// object comes with its own data (<paramref name="mapSpell"/>: the map object's spellID, see <see cref="NewArtifactInstance"/>).</summary>
    void GiveArtifact(HeroState h, string id, string? mapSpell = null, bool announce = false, bool found = false)
    {
        int pos = DollPositionFor(h, id, anyPosition: false);
        if (pos >= 0) PutToSlot(h, pos, id); else BagAdd(h, id);
        if (HasInstanceSpell(id)) h.ArtifactInstances.Add(NewArtifactInstance(id, worn: pos >= 0, mapSpell));
        Emit(new ArtifactGained(h.Id, id) { Announce = announce, Found = found });
        LogArtifactGained(h);
        RumourArtifactGained(h, id);
    }

    /// <summary>
    /// Learns a spell (unless <paramref name="force"/>, only when <see cref="CanLearnSpell"/> allows it): the hero's
    /// learn = FUN_00b545a0 (vf 0xec / 0xe8). Without a source the spell joins the known list (hero +0x204, what vf 0xdc
    /// reads) and FUN_00b4bb40 follows — even when it was known already: with Empowered Spells (0x46) its empowered
    /// version (FUN_00a34060), with its Master perk (FUN_00a33cf0) held its mass version (FUN_00a33eb0), each learned with
    /// that perk as the source. With a <paramref name="source"/> (a perk) only the book (+0x1e0) gets the entry and the
    /// source joins it (<see cref="HeroState.SpellSources"/>). Returns whether something new was learned.
    /// </summary>
    bool LearnSpell(HeroState h, string spell, bool force, string? source = null, bool silent = false)
    {
        // 00b545a0 (hero vf 0xe8 / 0xec, every learn, forced ones included) refuses SPELL_ABILITY_CUSTOM1..4 (00a34220:
        // 0x15c..0x15f) and a spell the Blood Rage test 00b4b810 rejects, before anything else.
        if (spell.StartsWith("SPELL_ABILITY_CUSTOM", StringComparison.Ordinal) || !SpellFitsRage(h, spell)) return false;
        if (!force && !CanLearnSpell(h, spell)) return false;
        if (source != null)
        {
            if (h.Spells.Contains(spell))
            {
                if (h.SpellSources.TryGetValue(spell, out var l) && !l.Contains(source)) l.Add(source);
                return false;
            }
            h.Spells.Add(spell);
            h.SpellSources[spell] = new() { source };
            Emit(new SpellLearned(h.Id, spell) { Silent = silent });
            return true;
        }
        bool learned = !KnowsSpell(h, spell);
        if (learned)
        {
            h.SpellSources.Remove(spell);
            if (!h.Spells.Contains(spell)) { h.Spells.Add(spell); Emit(new SpellLearned(h.Id, spell) { Silent = silent }); }
        }
        LearnFollowUps(h, spell);
        return learned;
    }

    /// <summary>Hero vf 0xdc (FUN_00b4c670): the spell is in the known list (+0x204), not only a sourced book entry.</summary>
    public static bool KnowsSpell(HeroState h, string spell) => h.Spells.Contains(spell) && !h.SpellSources.ContainsKey(spell);

    /// <summary>FUN_00a33eb0: the mass version of a spell (none for anything else).</summary>
    static string? MassVersion(string spell) =>
        spell.StartsWith("SPELL_", StringComparison.Ordinal) && MassSpellPerk.ContainsKey("SPELL_MASS_" + spell["SPELL_".Length..])
            ? "SPELL_MASS_" + spell["SPELL_".Length..] : null;

    /// <summary>FUN_00a34060: the empowered version of a spell, when the table has one.</summary>
    string? EmpoweredVersion(string spell) =>
        spell.StartsWith("SPELL_", StringComparison.Ordinal) && !spell.StartsWith("SPELL_EMPOWERED_", StringComparison.Ordinal)
            && Core.Spell("SPELL_EMPOWERED_" + spell["SPELL_".Length..]) is { } e ? e.Id : null;

    /// <summary>FUN_00b4bb40, after a plain learn (see <see cref="LearnSpell"/>).</summary>
    void LearnFollowUps(HeroState h, string spell)
    {
        if (h.HasPerk("HERO_SKILL_EMPOWERED_SPELLS") && EmpoweredVersion(spell) is { } emp)
            LearnSpell(h, emp, force: true, source: "HERO_SKILL_EMPOWERED_SPELLS");
        if (MassVersion(spell) is { } mass && MassSpellPerk[mass] is var perk && h.HasPerk(perk))
            LearnSpell(h, mass, force: true, source: perk);
    }

    /// <summary>Mass spells and the Master perk each needs (FUN_00a33e20 / FUN_00a33cf0).</summary>
    static readonly Dictionary<string, string> MassSpellPerk = new()
    {
        ["SPELL_MASS_CURSE"] = "HERO_SKILL_MASTER_OF_CURSES", ["SPELL_MASS_WEAKNESS"] = "HERO_SKILL_MASTER_OF_CURSES",
        ["SPELL_MASS_SLOW"] = "HERO_SKILL_MASTER_OF_MIND", ["SPELL_MASS_FORGETFULNESS"] = "HERO_SKILL_MASTER_OF_MIND",
        ["SPELL_MASS_DISRUPTING_RAY"] = "HERO_SKILL_MASTER_OF_SICKNESS", ["SPELL_MASS_PLAGUE"] = "HERO_SKILL_MASTER_OF_SICKNESS",
        ["SPELL_MASS_BLESS"] = "HERO_SKILL_MASTER_OF_BLESSING", ["SPELL_MASS_DISPEL"] = "HERO_SKILL_MASTER_OF_BLESSING",
        ["SPELL_MASS_STONESKIN"] = "HERO_SKILL_MASTER_OF_ABJURATION", ["SPELL_MASS_DEFLECT_ARROWS"] = "HERO_SKILL_MASTER_OF_ABJURATION",
        ["SPELL_MASS_HASTE"] = "HERO_SKILL_MASTER_OF_WRATH", ["SPELL_MASS_BLOODLUST"] = "HERO_SKILL_MASTER_OF_WRATH",
    };

    /// <summary>
    /// Whether a hero can learn a spell (hero spell interface vfunc 0xe0 = FUN_00b4b8c0, used by guilds, shrines and
    /// the spell shop through vfunc 0xe4): never SPELL_ABILITY_DARK_RITUAL or a MAGIC_SCHOOL_SPECIAL / NONE spell;
    /// runic spells need Runelore, warcries Blood Rage (HERO_SKILL_DEMONIC_RAGE), other spells a hero without Blood
    /// Rage (FUN_00b4b810); hero level ≥ RequiredHeroLevel; runes: Runelore mastery ≥ 1 (circle ≤ 2), 2 (3–4), 3 (5)
    /// (FUN_00419960); warcries: yes; mass spells need their Master perk, empowered spells Empowered Spells; circles
    /// 1–2: yes; Wisdom: circle 3 (circle 4 also when hero vfunc 0x31c &gt; 0 — not identified, not applied); the four
    /// combat schools need mastery + 2 ≥ circle; adventure spells: yes.
    /// </summary>
    public bool CanLearnSpell(HeroState h, string spell)
    {
        var def = Core.Spell(spell);
        if (def == null) return true;
        // Hero vfunc 0x174: skill mastery (EffectiveMastery) or a learned perk.
        bool Has(string id) => EffectiveMastery(h, id) > 0 || h.HasPerk(id);
        if (spell == "SPELL_ABILITY_DARK_RITUAL" || def.School is "MAGIC_SCHOOL_SPECIAL" or "MAGIC_SCHOOL_NONE" or "") return false;
        bool rage = Has("HERO_SKILL_DEMONIC_RAGE");
        if (def.School == "MAGIC_SCHOOL_RUNIC" ? !Has("HERO_SKILL_RUNELORE") : def.School == "MAGIC_SCHOOL_WARCRIES" ? !rage : rage) return false;
        if (h.Level < def.RequiredHeroLevel) return false;
        if (def.School == "MAGIC_SCHOOL_RUNIC")
            return EffectiveMastery(h, "HERO_SKILL_RUNELORE") >= (def.Level < 3 ? 1 : def.Level > 4 ? 3 : 2);
        if (def.School == "MAGIC_SCHOOL_WARCRIES") return true;
        if (MassSpellPerk.TryGetValue(spell, out var perk) && !Has(perk)) return false;
        if (spell.StartsWith("SPELL_EMPOWERED_", StringComparison.Ordinal) && !Has("HERO_SKILL_EMPOWERED_SPELLS")) return false;
        if (def.Level < 3) return true;
        if (def.Level == 3 && Has("HERO_SKILL_WISDOM")) return true;
        var skill = def.School switch
        {
            "MAGIC_SCHOOL_DESTRUCTIVE" => "HERO_SKILL_DESTRUCTIVE_MAGIC",
            "MAGIC_SCHOOL_DARK" => "HERO_SKILL_DARK_MAGIC",
            "MAGIC_SCHOOL_LIGHT" => "HERO_SKILL_LIGHT_MAGIC",
            "MAGIC_SCHOOL_SUMMONING" => "HERO_SKILL_SUMMONING_MAGIC",
            _ => null,
        };
        if (skill == null) return def.School == "MAGIC_SCHOOL_ADVENTURE";
        return def.Level <= EffectiveMastery(h, skill) + 2;
    }

    string? DoAnswer(AnswerChoiceCmd c)
    {
        var ch = S.Choice!;
        S.Choice = null;
        var h = S.Hero(ch.Hero);
        if (h == null) return null;
        var p = PlayerByIndex(h.Owner)!;
        // The join and flee boxes' third slot (CFleeJoinNotify / CFleeFightNotify slot 2): CMonsterCancelInteractionCmd
        // (00429650) only calls the monster's vf 0x18 — the hero and the monster stay as they are.
        if (c.Option == -1 && ch.Kind is "monster_flee" or "join_free" or "join_paid") return null;
        switch (ch.Kind)
        {
            case "chest":
                if (c.Option == 1) GainExperience(h, ch.Experience, modifiersApplied: true); else GiveOne(p, Purse.Gold, ch.Gold);
                RemoveObject(ch.Object);
                break;
            case "attack_or_defence_2": AddStat(h, c.Option == 1 ? "Defence" : "Attack", 2); break;
            case "attack_or_defence_1": AddStat(h, c.Option == 1 ? "Defence" : "Attack", 1); break;
            case "spellpower_or_knowledge_1": AddStat(h, c.Option == 1 ? "Knowledge" : "SpellPower", 1); break;
            case "shipyard":
                if (c.Accept)
                {
                    var err = BuildShipAt(O(ch.Object), p);
                    if (err == "not enough resources") Emit(new Message("shipyard_no_money", "You do not have enough gold and wood to build another boat."));
                }
                break;
            case "bank_search":
            case "fight_guards":
                if (!c.Accept) break;
                if (S.Obj(ch.Object).Guards.Count > 0)
                {
                    if (!Refused(h, -1, ch.Object))
                        StartBattle(h, -1, ch.Object, h.Pos, S.Obj(ch.Object).Guards.Select(g => new Stack(g.Creature, g.Count)).ToList(), siege: false);
                }
                else if (ch.Kind == "bank_search" && AdventureDb.BankFor(O(ch.Object).Shared.Type) is { } emptyBank && Db.Banks.TryGetValue(emptyBank, out var eb))
                    BankSearchedEmpty(h, O(ch.Object), eb);
                break;
            case "sanctuary":
                if (c.Accept) EnterSanctuary(h, ch.Object);
                break;
            case "border_guard":
                if (c.Accept)
                {
                    // COpenBorderguardCmd 0042efd0: the guard goes, then checker slot 16 (world vf 0x130 → vf 0x14 → vf 0x40) with the hero.
                    RemoveObject(ch.Object);
                    Emit(new ObjectVisited(h.Id, ch.Object, "border_guard_open"));
                    ObjEventBorderGuard();
                }
                break;
            case "monster_flee":
                // CFleeFightDialogLogEntry: Pursue! → the fight; Leave them → CMonsterFleeCmd.
                if (c.Accept) { if (!Refused(h, -1, ch.Object)) StartBattle(h, -1, ch.Object, O(ch.Object).Pos, S.Obj(ch.Object).Guards.Select(g => new Stack(g.Creature, g.Count)).ToList(), siege: false); }
                else LetMonstersFlee(h, ch.Object);
                break;
            // The join box (005a5d90 case 7, CFleeJoinNotify vtable 00e23684), free or for money: accept (slot 0, 005aaae0 →
            // 00607640) joins (CRemoveJoinMonsterCmd: pay, give the stacks, remove the monster); refuse (slot 1, 005aabf0)
            // sends CRefuseJoinMonsterCmd with +0x34 = 0 (0042c030: nothing happens) and opens the Pursue! / Leave them box
            // over the same monster (CFleeFightNotify, 005aa2f0 → 006aeec0) — see OfferFleeFight.
            // The computer's answer (00cdf1b0, OriginalAdventureAI.AnswerJoin) has two more forms: accept with Option
            // 10 + slot empties that slot of the hero's army first (army vf 0x10(slot, 0), no command); refuse with
            // Option 2 is CRefuseJoinMonsterCmd with +0x34 = 1 (0042c030 → CRemoveJoinMonsterCmd with the cost 009d0910
            // and the join flag clear, 0042c0f0): the monster is removed and nothing joins — no box, no fight.
            case "join_free" or "join_paid" when !c.Accept && c.Option == 2:
                RemoveObject(ch.Object);
                ObjEventNeutralsDefeated(h);   // 0042c0f0: checker slot 15 with the hero, after the monster goes
                ApplyPendingTeleport(h);
                break;
            case "join_free" or "join_paid" when c.Accept && c.Option >= 10 && c.Option - 10 < h.Army.Length
                                                && (ch.Kind == "join_free" || p.Purse[Purse.Gold] >= ch.Gold):
                h.Army[c.Option - 10] = null;
                S.Choice = ch;
                return DoAnswer(c with { Option = 0 });
            case "join_free":
                if (c.Accept) { JoinArmy(h, ch.Creatures); RemoveObject(ch.Object); ObjEventNeutralsDefeated(h); ApplyPendingTeleport(h); }
                else OfferFleeFight(h, ch.Object, S.Obj(ch.Object).Guards.Select(g => new Stack(g.Creature, g.Count)).ToList());
                break;
            case "join_paid":
                if (c.Accept && p.Purse[Purse.Gold] >= ch.Gold)
                {
                    GiveOne(p, Purse.Gold, -ch.Gold);
                    JoinArmy(h, ch.Creatures);
                    RemoveObject(ch.Object);
                    ObjEventNeutralsDefeated(h);
                    ApplyPendingTeleport(h);
                }
                else OfferFleeFight(h, ch.Object, S.Obj(ch.Object).Guards.Select(g => new Stack(g.Creature, g.Count)).ToList());
                break;
        }
        return null;
    }

    /// <summary>
    /// Haunt Mine (00afa9c0, called after a capture by CAdvMapMine 00b08d40, CAdvMapMineBase / CAdvMapDwarvenWarren
    /// 00ce3310 and CAdvMapAbanMine 008b5a80): when the visiting army's hero has HERO_SKILL_HAUNT_MINE (vf 0x174(0x6e)),
    /// n = min(((day counter (world vf 0xa8, 0-based) / 7 + 2) / 2) · 5, 25) CREATURE_MANES (0x21) are logged (vf 0x1c,
    /// 00afab01) and put into the mine's army (vf 0xc(stack, −1)); when they fit, RPGRoot ADVENTURE_HAUNT_MINE
    /// (`&lt;value=number&gt;`) flies over the hero (009c9120 type 2).
    /// </summary>
    void HauntMine(HeroState h, MapObject o, ObjState os)
    {
        if (!h.HasPerk("HERO_SKILL_HAUNT_MINE")) return;
        int n = Math.Min(((S.Day - 1) / 7 + 2) / 2 * 5, 25);
        LogCreaturesGained(h.Owner, n);
        if (!os.Army.TryAdd("CREATURE_MANES", n)) return;
        Emit(new ArmyChanged(-1, o.Index));
        Emit(new ObjectVisited(h.Id, o.Index, "haunt:" + n));
    }

    void JoinArmy(HeroState h, List<Stack> creatures)
    {
        // CRemoveJoinMonsterCmd (0042c0f0) with the join flag (+0x34): every stack of the monster with a count > 0 is
        // logged (vf 0x1c, 0042c1f8) and then added (00b4c200).
        foreach (var s in creatures)
            if (s.Count > 0) LogCreaturesGained(h.Owner, s.Count);
        foreach (var s in creatures)
            if (!h.Army.TryAdd(s.Creature, s.Count)) break;
        Emit(new ArmyChanged(h.Id, -1));
    }
}
