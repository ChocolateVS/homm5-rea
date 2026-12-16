# World object ids (object +8) at a new game

Every per-object hashed stream of the exe (witch hut skill, tree of knowledge price, abandoned mine resource, sphinx
riddle, treasure amounts, spell scroll / wand spells, creature bank rewards, hero income, …) is keyed by the object's
world id, `object +8`. This file is the trace of how those ids are given at a new game (H5_Game.exe 3.1, Ghidra; the
same code serves MMH 5.5, which patches no part of it). The model is `src/H5.Adventure/Engine/WorldIds.cs` (one rule
per construction, each with its exe address); tests `tests/H5.Adventure.Tests/WorldIdsTests.cs`.

**Status: wired for the maps traced to the end** (worldid3, 2026-12-11; ships worldid4; render starts, seer huts,
map heroes' armies worldid5, 2026-12-15; lighthouse / den / ship inits, stands, monster visual fallback, seer-hut timer
defaults worldid6). Every map-object class is traced; the replay `WorldIds.Compute(map, facts)`
takes the game's random picks (random towns, dwellings, monsters, artifacts, an abandoned mine's variant, a generated
army's stacks) from the set-up and stops only at a construction whose count is still open: a count that hangs on a
tracker draw (abandoned mine variant, generated army) AFTER an object whose visual starts are not replayed (a random
monster of a MONSTER_* group without entries — see "Render-side tracker draws"). A HERO_CLASS_NONE placeholder hero
a campaign extra fills is traced since worldid10 (one no extra fills makes nothing, worldid7). A new game of a map traced to the end hands
each object its id before the object's own set-up (`Adventure.SetupObjects`, `AdvState.WorldIds`), and every
per-object hashed stream keys on it (`Adventure.WorldId`); other maps (and older saves) keep the map index.
Coverage at a new game (every catalogue map that starts, all players, seed 7): MMH 5.5 115 of 115 maps traced to the
end (worldid5: 106, worldid4: 97), stock 3.1 73 of 73 (worldid5: 65, worldid4: 48); no map of either set has an object
whose visual starts are not replayed. Through the game start (worldid7): the tracker stream is also replayed past
the passes — the map heroes' ships (0041ad00), the reserve heroes' armies, the start heroes' draws, armies and map
objects (008e3900) — on every one of those maps of both sets (`WorldIdsTests.EveryMapIsTracedThroughTheGameStart`,
`Adventure.StartTrackerGap`). After the passes (worldid9) the ids are replayed through the pool fill — regions,
CTileGameInfoMap, the map heroes' ships, the reserve heroes, the pool heroes — which gives every hero of the game his
CHero id (hero +8, the Horn of Plenty's key: `WorldIds.Trace.HeroIds` → `AdvState.HeroWorldIds`): every map of both
sets, MMH 5.5 115 of 115, stock 73 of 73 (worldid10; the probe now requires it. worldid9 left 5 / 2: the reserves our
set-up did not build — A1C1M4 Wulfstan, A2C3M3 Hangvul, A2C2M2 Hero2, A2C3M4 Marder, each also a map hero — and
A1C1M2's region on floor 1 without an underground; both traced below). The scripts' random() has its own generator seeded with the world seed, never the tracker
(worldid8, below). A map without
an active player (A2C3M5) is refused at the set-up (`MapNotPlayableException`; the exe's 00705de0 → 00705800 → 007c2ce0)
instead of the index error it gave. No campaign lists A2C3M5 (campaign A2C3 ends at A2C3M4; the folder has no
map-tag.xdb a MissionTag could name), so the refusal cuts off no campaign start (`MapStartTests.EveryCampaignMission…`).

## The registry

- `NWorld::CRMVersionTracker` (vtable 00e1a540, ctor 0050dfe0), made by 0050c520 at 00c9faff before the world, seeded
  by its vf 0x28 = 0050e150 with the game seed. It is the registry, not a registered object. It also serves as the
  `IPointerSerialization` of a save (0050beb0: a pointer is written as -2 = null, -1 = the tracker, ≥ 0 = the
  object's id through its vf 0x18, 0x80000000 | n = the n-th external object; 0050bdb0 reads it back).
- Registration 00450480 (called by 106 constructors): id = the top of the free stack +0x74..+0x78 if it is not
  empty, else the counter +0x60 (1 at creation) and the counter is incremented; id → object +8, tracker → object
  +0x10, object → entry `id` of the 0x28-byte table +0x1c; the id is appended to the "new since the last commit"
  lists +0x48 and +0x54. 0050c020 also appends an object's id to +0x48 once (dirty mark; flag object +0xc).
- Commit 0050c550 (tracker vf 0): walks +0x48 and pushes the ids whose object is gone (null, or flag 0x80) onto the
  free stack, in list order; ids are reused last-freed-first after that.
- **The first commit is at 0041f58a, the last statement of 0041ecd0** (`world vf 0x94()` = the tracker, vf 0, then
  vf 4 = 0050c310 to drop old versions); the second at 00ca01b1 in 00c9fa80 after 0041f680 returns. No other commit
  is on the new-game path (pattern search over the whole exe: only 0041f58a and 00c56a5d, in 00c568d0, elsewhere).
  So **every id handed out before 0041f58a is 1 + the count of registrations before it** — no reuse, whatever died.

## Construction order (new game: 00c9fa80)

### Map-independent prefix (92 ids) — TRACED
| ids | what | exe |
|---|---|---|
| — | tracker 0050c520 + seed vf 0x28 | 00c9faff, 00c9fb12 |
| 1 | CWorld (00998fd0 → ctor 009978d0) | 00997be4 |
| 2–5 | 4 × CTrigger (world +0xdc: a 0x10-byte allocation = 4 slots) | 00997c38 → 00a7f360 / 00a7f34a |
| 6 | CObjectsNamesTable | 00c00240 / 00c00367 |
| 7 | CMagicSystem (no sub-objects) | 00a360d0 → 00a35e50 / 00a360b4 |
| 8 | CAdvMapObjectGroups (one object, not one per group) | 00450dc0 → 00450ce0 / 00450da5 |
| 9 | CRiddlesPool | 00ced6a0 / 00ced76b |
| 10 | CRumours | 008ea420 / 008ea4eb |
| 11 | CMultiplexingLogger | 009c9ea0 / 009c9fb6 |
| 12 | CWorldVariablesTable (no per-variable objects) | 0099e3c0 / 0099e483 |
| 13–52 | 8 player slots (loop 1..8): used 004ffa50 / empty 004ffb60, both CPlayer 004ff2a0 (never null): CPlayer, 2 × CTrigger (player +0x164 = 2 slots), CPlayerAIInformation (00c28f60 → 00c28ce0), CHeroesFilter (00c06cc0) | 004ff6dd, 004ff728, 00c28e80, 00c06d6e |
| 53 | CTemporaryObjectsPool (0041ecd0 → world vf 0x198) | 009934c0 → 009a8690 |
| 54–89 | world vf 0x12c: CStrategicGoalsTable, CObjectivesSystem, 8 × CObjectivesSet, CCommonObjectivesSet, CObjectivesChecker, 8 × (CStrategicGoals, CStrategicGoals, CStrategicGoalsGroup) | 009917c0 → 00aff640 / 00c615c0 / 00afc000 / 00aff380 / 00c220d0 |
| 90 | CArtifactsGenerator (vf 0x3c) | 00991830 → 009cf920 |
| 91 | CArtifactSetManager (vf 0x1e4) | 00991870 → 00b0b350 |
| 92 | CHeroesPool (vf 0x78) | 009918c0 → 00ce8740 |

Checked to register nothing on this stretch: 009987b0 (not called: 00998fd0's 4th argument is 0, pushed at 00c9fb18),
00828b80, 00c9e390, world vf 0x18 / 0x48, the player vcalls 0x3c / 0x218 / 0x220 / 0x228 / 0x1e4 / 0x70, 00c9f7b0,
00433e00 / 004acf40, magic system vf 0 (vf 0x34). Each vf 0x198 / 0x12c / 0x3c / 0x1e4 / 0x78 object is made only
when its world field is 0, which the world constructor guarantees.

### Floors (0041e600 → world vf 0x24 = 00999a60) — TRACED
Per floor, floor 0 always, floor 1 only when the map's underground byte (+0x54) is set: CWorldSyncSrc 00999500,
its 11 object lists (0099e730 ×2, 0099e810 ×2, 0099e8f0, 0099ed50, 0099e9d0, 0099eab0, 0099e810, 0099eb90, 0099ec70),
CTerrain 004afdd0, CHeroTrace 00c040d0 (floor vf 0x60) with its CDecalTargetsOption 00c053b0, then one CRMSyncBase
per 8×8 terrain block (004aff50; y outer, x inner; C division of map TileX / TileY, +0x4c / +0x50):
**15 + (TileX/8)·(TileY/8)** ids. The terrain file read 00a57d90 and 0041b2e0 make none.

### Map objects (0041e600: three passes over map +0x5c, list order) — partly traced
Pass 1: SAdvMapStatic (type 0x160bd480) whose shared +0x78 list is not empty; pass 2: the other statics (a failed
cast or a missing shared → 0041a7a0, nothing made); pass 3: every other type. 0041e570 makes nothing when the
object's floor (world vf 0x28, desc +0x54) is missing. After each constructor 0041aad0 → 0041aa40 runs the
object's init (part getters vf 4 / 0x20 / 0x1c → vf 0; then IInitializableObject vf 0), so an object's init ids
follow its constructor ids directly. The new-game flag (0041d360 param_7) is 0: pushed at 0041f6b0 and passed down
0041e600 (0041e73e) → 0041e570 (0041e5af).

Layers (ids, in order):
- **Base** 00ce1ac0 / 00ce1e10 = 4: the object itself (00ce1ce8 — this is the object's +8), CRMSyncBase (00cd7f80 →
  004b7370 → 004b0770), CRenderObject (00ce1160 → 008bb580), its CAnimatedCreature (008b94d0).
- **Interactive** 004b5380 = Base + 1 CTrigger (004b5230 forces the trigger list to 1; 00a7f360) = 5.
- **Flagged** 00452ba0 = Interactive + CAdvMapVisualObject (004b7370) + 2 render pairs (00452930: 008bb580, 00ce1160)
  + CTrigger (00452b1f) = 11. Army holder 00b08230 and mine base 00ce3550 add none.
- **Building** 00b06640 = Interactive (5).

| class (0041d360 dispatch) | ids | status |
|---|---|---|
| Static 00a80000 (passes 1–2) | 4; pass 1 = the statics whose shared has passableTiles (shared +0x78, reader 009ff010: blockedTiles +0x54, holeTiles +0x60, activeTiles +0x6c, passableTiles +0x78), pass 2 the others | TRACED (worldid10: the reader's base is the shared's start — the type registration 00a224b0 allocates the 0xec-byte AdvMapStaticShared and runs its layout 009ff4f0 → 009ff010 with ECX = the allocation (Model +0x44, AnimSet +0x4c, blockedTiles +0x54 … passableTiles +0x78), the refcount at +8 that the map object's CPtr counts) |
| HillFort, Sphinx, Cartographer, Shipyard, Shrine, Tent, Sign; Treasure (a TREASURE_RANDOM picks one treasure first, 0041b350) | 5 | TRACED |
| Building: Sanctuary, teleports (SUBTERRA_GATE, MONOLITH_*, WHIRLPOOL), Tavern, Black Market, Spell Shop, every other type (witch hut, tree of knowledge …) | 5 | TRACED (market / shop stock is not made at load: 009ce1e0) |
| Building: creature banks (CRYPT, CYCLOPS_STOCKPILE, NAGA_BANK, PYRAMID, DRAGON_UTOPIA, DEMOLISH, UNKEMPT, DWARVEN_TREASURE, BLOOD_TEMPLE, TREANT_THICKET, GARGOYLE_STONEVAULT, SUNKEN_TEMPLE, NAGA_TEMPLE) 009cc7e0 | 6 (second CTrigger 009cca54; guards not made at load) | TRACED |
| Building: LIGHTHOUSE, DEN_OF_THIEVES 00bca960 | 11 | TRACED |
| Building: SHIP_GALEON 008e3130 | 11 on water, 0 on land ("Remove ship on land"; ours removes it too, `SetupBoats`) | TRACED (worldid4): 00c0f400 runs on STerrainInfo (floor vf 0x5c → vf 8, +0x14; serializer 004faaf0) at trunc x, trunc y clamped to TilesX−1 / TilesY−1: water when the four vertex levels (chunk 7, +0x28 rows) are all 0; else not water under a TT_BIG_WATER layer (00c0f340: AdvMapTile +0x60 == 0xb with weight at a corner); else water when the half-tile water mask (chunk 10, +0x48: 4-byte row pointers, row 2y+1) at column 2x+1 is above 0x8c — `TerrainPassability.IsWater` |
| Mine 00b09000, Garrison 00ca4ae0, Dwarven Warren 00457be0 | 11 + one CCreature per filled slot among the first 7 raw `armySlots` (init 00b08a60 / 00ca4980 / 004578b0 → 00b08450 → 004bd4d0) | TRACED (no CArmy object; CGhostEnchanted only in ghost mode) |
| Monster 004effd0 (random: 0041ca20 picks the creature first) | 5 + min(7, creature + raw AdditionalStacks items, empty items included) CCreatures (004f0656) + a render pair (004ef190) when the first stack is a live creature | TRACED |
| Artifact, ARTF_RANDOM_SPECIFIC | 5 + CArtifact (init 004ec660) + CArtifactCastingSource for WAND_OF_X (00ca7ce0) | TRACED |
| Artifact, random (0041bc30) | the generator's pick (009cf1e0: Type 0..2 one class, 3 any; seed 008e7a40(world seed, trunc x, trunc y, trunc z of the position, FISTP chop)) is a CArtifact of its own (009cf5ba, never set up: no casting source; released by vf 0x14, its id dies), then the object 004ece90 (5) and its init's CArtifact (+1, +1 for WAND_OF_X — stock ARTF_CLASS_MAJOR, MMH ARTF_CLASS_MINOR, CanBeGeneratedToSell); no candidate = nothing. Own id = the second. Generator counts: the pick +1, the release −1, the init +1 (009cf5f0: every artifact made through the generator counts, a placed hero's included, in pass order) | TRACED; ours picks on that seed (`Adventure.SetupObject`) |
| Stand 008b28d0 | 4 + 3 × (StandShared States + 1) (008b2550, 008b23e0) | TRACED |
| Prison 00455ea0 | 5; + when RandomHero is 0 and a PrisonedHero is set: the CHero chain with two army passes (009aaed0), then hero set-up vf 0x2c = 00b56f40 (00456185): a casting source per WAND_OF_X + 4 CTriggers (hero +0x210's 4 slots), + a creature for perks 0x73 / 0xb5 (Skills.xdb index; day-dependent: GAP), then the generated army when the army is empty (009a96d0 → vf 0x1f0(1)) | TRACED (perk creature, generated counts that depend on the draw: GAP) |
| Seer hut 004f2b50 | 5; with an award (argument +0xa4 ≠ 0): + 2 CCommonObjective (00afbea0: the first on a copy of the quest with Kind 1 = MANUAL, the second on the quest's Kind with IsHidden; both with TakeContribution forced to 1), then IInit 004f22e0 hands both to the common set (vf 0xc = 00afba60 → 00afb270): per CCommonObjective one CObjective per player object (the set's 8 pairs, 00aff680; 00afb530 → 00c61460 → 00c60eb0), counted as in "Seer huts / map objectives" below: 5 + 2 + 8 × (parts(MANUAL) + parts(Kind)) | TRACED (`WorldIds.ObjectiveParts`); a Timeout / Holdout / CheckDelay the map leaves out keeps the record's -1 (SAdvMapSeerHut ctor 00a19a40 → 00a18e10: record +0x50 / +0x54 / +0x58 = -1, Kind +0x40 = 1; the reader 00adae90 writes only what is there; worldid6); Kind 9 (CAPTURE_ANY_TOWN_IN_WEEK): 00b45b70 makes the kind 0x13 (CAPTURE_ANY_TOWN) condition and wraps it in 00b45810(condition, 7), the 7-day limit (00b45e22): one object more than kind 0x13 (worldid6); 00aff680 / 00afb270 take player i = 1..8 when world vf 0x68(i) is set and its dead bit (+8 bit 31) is clear: the 8 slot players come from the world constructor and nothing on the way to the passes kills one (0041ecd0 before 0041e600 and its world vf 0x198 / 0x12c (009917c0: the common set 00aff640) / 0x3c (00991830) / 0x1e4 / 0x34 / 0x78, one level; 0041e600 up to the passes: no player call; worldid7) — TRACED one level |
| Dwelling 009a6a00 (random 0041b9f0) | 11 + one stack per entry of the shared's guards: init 009a7700 → 009a71f0(week, full = 1) rebuilds the guard list (004bd4d0 → 004bd2f0 → 00450480; the military posts — the earlier "no guards during the passes" reading was wrong, town helper 0355406e); FIRE_LAKE / REFUGEE_CAMP / ELEMENTAL_CONFLUX: vf 0x110 (no ids; one visual start) and one raw tracker draw. Random: one dwelling or none (RandomType 1/2/3 → list index 0/1/2, 4..7 and 8 → index 3; race by RndSource, else a world-seed hash) | TRACED |
| Abandoned mine 008b5d60 | 11 + (W = Σ max(weight, 0) > 0: r = T() % W unsigned, the first variant with r < the running sum; its filled slots k < 7, 00b08450) | TRACED; MMH 5.5's shared has no variants (no draw); stock: the set-up's own draw (worldid5: the render starts are replayed), GAP only after an object whose visual starts are not replayed |
| Town 00cd6bc0 (random 0041b5e0: one or none) | Flagged + (Type ≠ 0 with an Exterior) 3 per Exterior `upgrades` item (stock / MMH: 10, RandomTown 1) + CArmyPlacement + CTrigger + CHeroesFilter; init 00cd79d0: with a live owner the garrison hero (009aae90: the CHero chain with ONE army pass, then set-up vf 0x30: wands + 4 CTriggers), one CCreature per garrison slot with a creature and count > 0 (no cap), the generated army when the hero's army is empty, and when no garrison creature was made in a neutral town one CCreature of TownTypesInfo NeutralCreature (00413550 = table 00f912a0 + 8 + type·0x10c, +0xa0; count 2 × growth — now also in our towns). Tracker draws at the init: mage guild, runes, warcries | TRACED |
| Hero 0041cf10 | nothing when the owner is PLAYER_NONE (the world's list has no player 0) or not in the game (vf 0x6c == 4); else CHero, CRandomGenerator, CKillsCounter, (CKillsCounter + CAvenger with HERO_SKILL_AVENGER), CArmyPlacement, war machines (catapult, then ballista, tent, cart by flag), a CArtifact per artifact, 2 × the army's CCreatures (009aa440 twice), then the map object 008e2640 (base 4 + render pair 008df730); own id = the map object's. No set-up on this path; an EMPTY army is generated in the chain: 009aaed0's second army pass 009aa440(…, 1) ends in 009a96d0 (0045a320 counts no filled slot → "Hero … without army. Generated standard full army for this hero." → vf 0x1f0(1), its draws on the tracker), + one CCreature per generated stack, before the map object (worldid5; the earlier "no generated army" reading missed the flag of the second pass) | TRACED (HERO_CLASS_NONE placeholders 0041cc60: none when no campaign extra fills it (worldid7), a filled one as in "Placeholder heroes" below (worldid10); "unused slot = vf 0x6c 4" UNVERIFIED) |
| other types | none | — |
| Ghost mode only | a companion object per map object (00c64020), CGhostEnchanted per monster / mine / warren | N/A outside ghost mode |

Indirect calls once assumed to make no ids, now checked one level against the 190 vtable slots that reach 00450480
(worldid3): 0041aad0's floor vf 0xc = 009990d0, world vf 0x40 → groups vf 0, world vf 0x140 → names vf 0x18, world
vf 0x54 = 00995420; 00451f10(0) is the object's own CTrigger; the render helpers' 0x8c / 0xd8 / 0xac / 0x110 (no
CAdvMap* class has a reacher there); 00cd5be0's parameter calls (NDb objects); 00cd1650 (a struct copy); 00c64020's
tail (ghost mode only). Not followed below that level. Still open: the 9 indirect calls of 00451c90 (dwelling init).

### After the passes, before the first commit (ids of later objects; not modelled)
In order (worldid3): regions (map +0xb0: CAdvMapRegion + 3 CTriggers each, 00999040 → 009972e0; worldid10: only for a
record whose floor exists — 0041e912 world vf 0x28(record +4) = 0098d230 indexes the floor list world +0x30, empty from
the world constructor 009978d0 (+0x30 / +0x34 = 0) and appended by 00999a60 per floor it makes (0099d300 at 00999ac4),
so floor 1 of a map without an underground (MMH A1C1M2) or any other floor is null and 0041e919 skips the record: no
object, no id); CTileGameInfoMap
(1; its per-floor fills make none, one level); a ship per hero on water (0041ad00: world vf 0x88 = +0x5c, the CHero
list in creation order; a hero whose tile game info +8 == 2 gets CAdvMapShip 008e3320 = 11, if a ship shared exists);
reserve heroes 0041c600 (per map player 1..8 — every slot: a player whose vf 0x6c is 4 is set to 0 (vf 0x70(0)) and
gets his reserves too —, per entry of its list +0x34 that 00420bd0 resolves — with no check against a hero of the game
of the same shared (worldid10: 009aacb0 → 009aa5f0 always makes a new CHero; so a reserve that is also a map hero, as
A1C1M4 Wulfstan, A2C3M3 Hangvul, A2C2M2 Hero2, A2C3M4 Marder, gets a second CHero and his armies are drawn; ours rolls
those armies on the tracker in the same order without keeping the second hero or an absent player's reserve: GAP for
the duplicate's and the absent player's later play) —: 0041c4b0 with 0041c600's third argument,
the flag 0041ecd0 pushes from [ESP+0xe8] — the one 0041eeb5 tests before the pool fill and 0041ed04 before vf 0x198 /
0x12c, 0 at a new game — so 009aaed0 (two army passes; an empty army is generated in the second, 009a96d0 → vf 0x1f0(1),
worldid9: our set-up now draws it), set-up vf 0x30 (wands + 4), player vf 0x16c (CHeroArmyRestoreResurrector, 1), vf
0x1f0(1) the generated army (draws), player vf 0x10 when the entry is the player's +0xc hero, pool vf 0); ghost mode
00bc8910 (none outside it); 00c9f410 (no ids) builds the pool's list: the map's AvailableHeroes (AdvMapDesc +0x204,
shared references — ours read them as text before worldid9, so every map took HEROES_ANY), and on a Maps/Multiplayer
map (00c9d9e0) with a non-empty list 00c9f330 appends HEROES_ANY's heroes of town type 9 then 10 (Version 1) or 10
(Version 2), not ScenarioHero, not listed yet; the hero pool fill world vf 0x74 vf 4 = 00ce8220(list, map +0x2f4) (the
list, or HEROES_ANY when it is empty: every entry whose shared the pool does not hold — vf 0x14, keyed by the shared;
map heroes (0041ce20), prisoners (00455ea0) and reserves joined it by pool vf 0; a garrison hero did not: 00cd79d0 →
009aae90 → 0063ee50 is a CPtr store at town +0x6c, no pool call on the way — gets a new CHero via 009aafa0 → 009aa5f0,
a ScenarioHero too (vf 0x40 only leaves him out of the rollable list): CHero, CRandomGenerator, CKillsCounter,
(Avenger 2), CArmyPlacement, the catapult and the war machines of the editable 009aafa0 builds — 00420600 clears it,
009a9cf0 combines it with the shared's own Editable (shared +0x168) under the mask of 00420980's struct (0), so
SFLB_CombineEditablesStep 009a9c40 copies the shared's Ballista / FirstAidTent / AmmoCart (+0x50..+0x52) and
009a94e0 adds them —; no artifacts (009aa300 is only 009aacb0's), army or set-up); start heroes 0041bf80 (no
CHero: pass 1 one raw tracker draw per player seeds pool vf 0x34 = 00ce7f50, Range(draw, 0, n − 1) among the race's
pool heroes; then the generated army, the map object 008e36c0 (4 + 2), a ship (11) on water; town-less players one
more draw % n); the moons (CMoonsSystem 1, world-seed hash); objectives 0041ae60 (one per player i = 1..min(8, N),
N = SObjective records (0x134) at map +0x120: the conditions factory (1, dies), then CObjective: +1 each for
rec[0x15] / [0x16] / [0x40] ≥ 0 (when the condition object is set), award effect 1, composite 1 if byte +0x52, comments
1 if the list rec[0x17..0x18] is not empty, CTrigger 1, the objective 1 — map +0x120 is the AdvMapDesc's
`ScenarioInformation` list (reader 00a0eca2 → 00a28e80, the same SObjective list reader as a player's `Objectives`
00adf9b0, records read by 00adf4f0 with the seer-hut field names; worldid6)); player vf 0x194 (2 fog objects per floor per player, all 8); world vf 0x190 (2); the puzzle map (1, + one
tracker draw % |grails| with a Grail; guard UNVERIFIED); world vf 0 = 00997f60, the game start (sets +0x58, new day
0098f7a0, player vf 0x214, the start trigger = map scripts: GAP). Then commit 1 (0041f58a) frees what died (the
conditions factories, every random artifact's pick, the cleared generated-army creatures) and later ids reuse them.
Hero ids (hero income stream): the start heroes are pool heroes, so their ids are the pool fill's; the replay
(`WorldIds.AfterPasses`) runs through the pool fill and stops there (the start heroes' map objects, the moons, the
objectives, fog and the puzzle map make no hero). A hero's id is the CHero's own registration, the first of its chain
(00b595a0 → 00b58dc0 registers at 00b5922c before the generator 008c06c0): a map hero's step begins with it, a prison's
comes after the prison (5), a garrison hero's after the town's own parts. A hero the replay does not reach keys on our
hero id (GAP: heroes made later by scripts). A filled placeholder's id is its chain's first (the extra's shared hero).

### Tracker draws on the way (vf 0x20 = 0050bcf0 on tracker +0x64; not ids, but they set the tracker stream)
Every reduction is an unsigned DIV of the raw draw (MS LCG twice, (s2 << 6) ^ (s1 >> 7)). In order:
1. the world seed, raw (00997bee: `ExeHashRandom.WorldSeed`);
2. per used player slot with a random race, % n (00c9fc00);
3. per player with a random start town, % n (00c9f9dc);
4. in pass-3 list order (reached as world vf 0x94 / 0x98, object +0x10, or 0041d360's floor record [0] — all the tracker):
   a random monster (0041ca20: a raw draw as a fraction when the lower group exists, then % n), then the monster's
   stack sizes (004ee750, inside 004effd0); a random treasure % |TREASURE_ANY| (0041b3b7); a random town % n at the
   first usage threshold with candidates (0041b8e2 — our `DrawTownSpecialization`); a town's init (00cd79d0): the mage
   guild L1..5 (school A, school B, the rest, one more for +0x1f4), runes L1..5, warcries L2, L3 (no draw when a list
   is empty); an abandoned mine % W (008b5930); a FIRE_LAKE / REFUGEE_CAMP / ELEMENTAL_CONFLUX dwelling one raw draw
   (009a71f0: index ROUND(n · u · 2⁻³²) over shared +0xfc); a generated army one raw draw per roll (00b513e0, hero
   +0x10 = the tracker, not the hero's CRandomGenerator nor ours);
5. after the passes: the reserve heroes' generated armies, the start-hero seeds and their armies, the town-less
   position draws, the Grail pick; then the game start's scripts. Render starts after the passes (worldid7): the map
   heroes' ships (0041ad00) before the reserve heroes, each start hero's map object after his army. The scripts' random()
   (advmap 005dfc30 → IAdventureMap vf 0xc = CWorldScriptSystem 0098d090 → its +0x10 vf 0x10 = 008c0470) is NOT on the
   tracker (worldid8): the world's script system is made by the world ctor 009978d0 (00997e84: 009911d0, world +0x1d0;
   the factory 0099ae60 → 0099a820 only serves loading), and its +0x10 (a CPtr<IRandomGenerator>, serializer 0099e240
   field 4) is a fresh CRandomGenerator (008c06c0 → 008c05f0, ECX = 0: not registered with the tracker) that 00992d00
   (world vf 0x200 = 009941a0, from 00c9fa80 at 00ca01c8, when it loads advmap-startup.lua and the map script) seeds
   with the world seed (vf 4 = 008c07b0 ← world vf 0x124 = +0x50). Ours: `AdvState.ScriptRandom`. A start script's
   random() therefore leaves the tracker stream alone. Loading a saved game does not reseed it (worldid9): world vf
   0x200 is called through a world only at 00ca01c8 in 00c9fa80, the game's creation from a map (a scan of every
   CALL [reg+0x200] finds no other world caller; its callers 00820830, 00c1d4f0 and 007e0b0d were not classified), and
   a load builds the world through the factory 0099ae60 → 0099a820; the generator comes back as field 4 of the script
   system's serializer 0099e240 (0060aed0, a CPtr; its state +0x24, 0x75bcd15 at construction, written by the class's
   own serializer — TRACED (worldid10): the class's ISerializable (vtable 00e51264, at the object's virtual base) vf 0xc =
008c0830 writes the base (004500a0, field 1) and then field 2 = serializer vf 0x28(2, object +0x24, 4 bytes); the
interface 00e51284 (object +0x1c) seeds +0x24 by vf 4 = 008c07b0 and draws by vf 0x10 = 008c0470 on the same field).
So a load restores the state and does not reseed. Ours: `AdvState.ScriptRandom` is saved and kept.
Not on the tracker: random artifacts (008e7a40 position hash), random dwellings' race (world-seed hash), hero set-up
and the moons (world-seed hash).

**Ours (worldid4): the gameplay draws are on the tracker, in this order** (`AdvState.Tracker`, `ExeHashRandom.TrackerNext`;
the game seed seeds it, the world seed is its first draw): the slots' random races (00c9fc00 over the slot's race list
00c9e9f0: the player's towns' races (only the MainTown when set; a random town gives every race), else its heroes'
(only the MainHero), plus the reserve heroes' when both are empty, else every race — one entry sets the race without a
draw; UNVERIFIED: the per-object lists +0x164 / +0x168 are not parsed), the start towns of players without a MainTown
(00c9f7b0: their towns of their race or TOWN_RANDOM_TYPE, % n; player vf 0x30 = +0x140 taken as "in the game":
UNVERIFIED), then per pass-3 object in list order: a random town's specialization, the town's init (the garrison hero's
generated army first, then the guild, runes and warcries; in a network game the start levels' extra draws before them),
a random monster's two draws and every stack's size (004ee750), a random treasure, a dwelling's random creature offer
(009a6040: u % 100 + 1 ≤ chance per creature, the dwelling's +0x10 — the tracker), a shrine's spell (00a80990 passes its
+0x10 to the magic system: runic slot 4, else the slot 0xc deck), an abandoned mine's variant, a single-creature
dwelling's creature, a prison hero's generated army; after the passes the reserve heroes' armies, the start heroes
(pass 0 the chosen ones, pass 1 one raw draw each → Range(draw, 0, n − 1) over the race's heroes in the pool's list order:
AvailableHeroes or HEROES_ANY order; UNVERIFIED: the map-made pool heroes ahead of them are left out), the random
prisoners' armies, the tavern refill's player picks and the Grail (floor 0 first). A map hero's empty army is generated
at the hero's place in the pass (009a96d0), as a prison's.

**Render-side tracker draws (worldid5): every start of an animated visual draws once, and they are replayed.**
008b8710(name) — reached by 004b6400(visual) = "idle00" and 004b6480(visual, name) through 008b96a0 — makes ONE raw
draw (used as T() % min(L, 10000)) when all of these hold: the CAnimatedCreature (render object +0x2c, made by 008bb580
with the tracker) has an AnimSet (+0x24); 00c84c10 finds in it the first `animations` Item whose Kind equals the name
(strncmp, case-sensitive; SAnimSet +0x44, 0x18-byte items) and whose Anim is a BasicSkelAnim with a file; the length
L ≠ 0; creature +0x3c is clear (0 at construction). L = 008b7f10(name, 0, 0) = trunc(fl32(control duration) × 1000 /
speed): 2000 when 008b7cd0 fails (no model, the model's Skeleton missing, the animation file bin/animations/<uid>
missing); the control duration is GrannyGetControlDuration = the animation's Duration / SpeedFactor (LoopCount 1;
BasicSkelAnim +0x5c); speed 008b7830 is 1.0 for "idle00" and "idle01". Only L > 0 matters for the stream (one raw draw
whatever L is). Ours: `VisualStart.Length` (the .gr2 Duration through H5.Granny, headless) and
`Adventure.VisualDraws.cs`. Over the stock and MMH data no idle00 / idle01 of a map shared has L = 0 unless the Kind is
missing (shortest: the catapult, 33 ms).

Where the starts are (TRACED unless said):
- **Every object's base constructor** 00ce1ac0 / 00ce1e10 → 00ce1160(object, shared Model +0x44, Effect, AnimSet
  +0x4c): the render pair, then the object's vf 0x110, which is the base 00ce08b0 (004b6400 on the main visual) while the
  base constructor runs: one idle00 start per object whose shared has an AnimSet with idle00 — statics, treasures,
  artifacts, buildings, mines, … alike (the earlier "special dwellings only" reading was wrong).
- **Statics** (passes 1 and 2, 00a80000): the base start; one more (004b6dd0 + 004b6400) when the map object's
  ScalePercent (desc +0x88; called AnimSpeed here before) is not 100.
- **Flagged objects** (00452ba0: mines, abandoned mines, garrisons, warrens, dwellings, towns, lighthouse / den,
  ships): after the base start, 00452ad0 → 00452930 makes the second visual (+0xd4; same Model / AnimSet) and calls
  00ce1160 again — vf 0x110 is now 00451f30: idle00 on the main visual, idle01 on the second — then vf 0x110 once more:
  idle00 ×3 and idle01 ×2 in all. The owner set-up 00451c90 ends in vf 0x110 again (idle00, idle01): mine init
  00b08a60, garrison 00ca4980, warren 004578b0, abandoned mine 008b59d0 (00b081d0, THEN the variant draw 008b5840),
  dwelling init 009a7700 (after 009a71f0; the single-creature types: vf 0x110 = 00ce08b0, one idle00, BEFORE their
  creature draw), town init 00cd79d0 (after 00cd6460's start levels, before the garrison hero and the guild).
- **Towns** 00cd6bc0: the flagged starts, then 00cd5be0: one visual per Exterior `upgrades` item (its Model, the
  Exterior's AnimSet), each started; the init's vf 0x110 = 00ccf320: 00451f30, then every Exterior visual again.
- **Monsters** 004effd0: [the random pick's draws] → the base start on the map's shared (a random monster: on the
  picked group entry's shared) → the stack sizes 004ee750 → 004ef190: 00ce1160 with the creature's MonsterShared
  (creature +0xd4) Model / AnimSet → two starts. Each of the two the MonsterShared leaves empty (both without one) is
  taken from the creature's CreatureVisual (004bcbc0) AnimCharacter (+0x88, reader 00ad7580; an SCharacter, 004f0dc0):
  Model +0x44, AdvMapAnimSet +0x54 (004ef2d1..004ef331; worldid6).
- **Lighthouse / den of thieves** 00bca960: the flagged starts; its init 00bca440 (IInit vf 0, vtable 00e8593c) is the
  owner set-up 00451c90 (the main part's vf 0x110 = 00451f30 through the thunk 00bcafd0; vf 0x8c = 00454810 → 004a5020,
  no start), then for an owned one the owner's counter (player vf 0x12c = 004fb720 lighthouse type 0x1a, vf 0x134 =
  004fb760 den type 0x26; no draw) — idle00, idle01 (worldid6).
- **Ships** 008e3130 (on water): the flagged starts; init 008da1d0 (IInit vtable 00e546f4): 00451c90 (vf 0x110 =
  00451f30 via 004586d0), then world vf 0x50 = 00995400 (the ship list 00c61bc0, 0050c020; no draw) (worldid6).
- **Stands** 008b28d0: the base start; per StandShared `States` item 008b2550: a render object from the item's Model
  (+4), Effect (+0x14), AnimSet (+0xc) (008bb580, as 00ce1160), a new visual (004b7370 + 004539f0) started by 004b6400
  — idle00 with the state's AnimSet; then 008b23e0 the same with no model / AnimSet (008bb580(…, 0, 0, 0, 0, 1)): no
  draw (worldid6).
- **Random treasure** 0041b350: the pick's draw, then the object on the picked shared. **Random artifact** 0041bc30:
  the object on the picked artifact's ArtifactShared (009cf8a0).
- **Heroes on the map** 008e23a0: the base start on the AdvMapHeroShared, then 008df730: 00ce1160 with the
  HeroCharacterAdventure character (ColourModels by owner, else Model; AdvMapAnimSet +0x54) → vf 0x110 = 008da670
  (one start) and one more 004b6400. 008da670 (worldid7, TRACED): the object it asks (interface 3 vf 8 = 008e5060 →
  008e44e0: map object +0xac, which 008dd550 sets to the WORLD — not the hero, as worldid6 read it) answers vf 0x138 =
  00c61b10, world +0x84: a visuals-off flag (setter vf 0x13c = 0098c600 with the nesting count 00ffad40, read by
  0098c340), 0 from the world constructor 009978d0 and set only inside save / restore brackets (00b0f580, 00bc5480;
  no vf 0x13c call on the set-up path 0041ecd0 / 0041e600 / 0041d360): clear, so the start is made; the object at −0x1c
  (008da670's this = object +0x190: map object +0x174) is the ship the hero is aboard — 0 in the constructors
  008e2640 / 008e23a0, set only by 008e0d40 (interface-5 vf 0x28) when a ship's 008def60 boards him — then 004b60a0
  (008baa90: a queue entry, no draw) and the ship's vf 0x110 (00451f30: idle00, idle01).
- **Map heroes' ships** 0041ad00 (after the regions and CTileGameInfoMap, before the reserve heroes), per map-hero
  object of the world's list (world vf 0x88, creation order) on a tile whose game info +8 is 2: 008e3500 — the ship
  shared by the hero's town (hero vf 0x254 = 00b4c0e0 → 0045a0e0: HEAVEN / PRESERVE / ACADEMY / FORTRESS Galeon,
  DUNGEON / NECROMANCY / INFERNO / STRONGHOLD Junk, else Galley; 008dd470 over the paths of 00dc6120..00dc6160), the
  ship 008e3320 (flagged 00452ba0: base start + flagged starts), its init IInit vf 0 = 008da1d0 (00451c90: idle00,
  idle01; world vf 0x50), the boarding 008def60 → 008e0d40 (no draw; no hero vf 0x110). Ours: `PassHeroShipVisuals`
  (tile game info +8 == 2 taken as our water tiles). The writer is 00990800 (CTileGameInfoMap's per-floor fill, from
  world vf 0x148 = 00997530; the 0x24-byte records via 00bcc600, read by 00bcc310): +8 = 5 for a tile within the map's
  border (world vf 0x68) or where 00c0e3f0 holds (terrain +100 set and its +0x28 byte > 0x1f), 4 for a tile in an
  object's vf 0xbc tile list, 3 where 00c0f340 (a 0xb layer) or 00c0e420 (terrain +0x6c byte 0) holds, 2 where 00c0f400
  (the ship rule's water test) holds, else 1 or 3 (00c0e440). So "2" is 00c0f400 after those. TRACED (worldid10): our
  water test is that very fill — `TerrainPassability.Build` is 00990800 (border 5, the objects' passableTiles = the
  floor list +0x6c of objects whose vf 0xbc list is not empty (00997160), 00c0e3f0 (underground and the level > 0x1f)
  5, 00c0f340 / 00c0e420 (chunk 15 = 0) 3, 00c0f400 2), and `IsWaterTile` is its kind 2 (`MapLoader`: Terrain = Water
  only for TileKind.Water), so a hero on such a tile gets no ship in ours either. Shipped maps with a hero on water:
  A2C2M2 (Metlirn, Ferigl; both sets).
- **Start heroes** 0041bf80 → 008e3900 (after each hero's generated army; worldid7, TRACED): 008e36c0 → 008e2640 (the
  hero object's starts above, on the hero's AdvMapHeroShared, hero vf 0x250), on water 008e3500 (the ship, as above),
  the reveal 0098f4e0; back in 008e3900 vf 0x20 (008de120: the hero link, no draw), vf 0x9c (008da6e0: the rotation
  00ce1900, and the ship's vf 0x9c; no draw), vf 0x110 = 008da670: one more character start, and the ship's 00451f30
  when he is aboard. Ours: `StartHeroVisuals`.
- **Placeholder heroes** 0041ce20 → 0041cc60 (HERO_CLASS_NONE, shared +0xf8 = 0; TRACED worldid10): game vf 0x54 and
  a campaign extra hero left (record count +0x28) → 00c44170 / 00422770 take the next extra (counter + 1 even when its
  key does not resolve: 004a6740 = 0 → no hero), 00420b50 copies its editable; 009aafa0 → 009aa5f0 makes the chain as
  for a pool hero — CHero, CRandomGenerator, CKillsCounter (+ CKillsCounter, CAvenger with HERO_SKILL_AVENGER among the
  record's skills / perks or the shared's primary), CArmyPlacement, the catapult and the machines of the extra's shared
  (009a9cf0 under the record's mask 0xec, bit 0x10 clear); no artifacts — and then its vf 0x384(argument) = 00b56b50 (the
  talisman spells of a Stronghold hero, vtable 00e7e484 + 0x384; no registration by direct-call reach, no tracker draw:
  `GrantTalismanSpells`); hero vf 0x2e4 = 00b5ab60 (AllowQuickCombat +0x22d = placeholder record +0x130); 009aa580(map
  hero record, 1) → 009aa440(hero, record +0x8c, 1): one CCreature per stack of the PLACEHOLDER record's army (first 7,
  creature and count > 0), then 009a96d0: the generated army of the extra's hero (his town, his specialization) when it
  is empty (vf 0x1f0(1), on the tracker); 009aa5a0(hero, record): 009a94e0 sets the machines again (vf 0x68 adds a
  missing one = one registration, vf 0x6c removes) from the placeholder record's Editable (+0xb0) when its OverrideMask
  (+0x114) has bit 0x10, else from the record's shared hero (+0x7c → +0x168). 0041ce20 then adds him to the pool and
  0041cf10 makes the map object 008e2640 on hero vf 0x250 — the extra's shared — (4 + 2; visual starts as any map hero),
  and 0041ad00 gives him a ship on water by his own town. Ours: `Adventure.PlaceholderExtra`, `PlaceholderMachines`,
  the pass's pre-rolled army, `WorldIds.IFacts.PlaceholderHero`; a placeholder no extra fills returns 0 before it makes
  anything and 0041ce20 makes no hero, no map object, no id and no draw (worldid7).
- GAP (the replay marks the stream untraced from the first such object on, `Adventure.VisualGap`): a map hero without a
  shared hero. (A random monster that picks a creature of two group files is traced, worldid8: 0041ca20
  hands 004effd0 the drawn entry's shared, so the visual takes the file of the group it was drawn from —
  `AdventureDb.MonsterGroupFiles`; a GAP remains only for a MONSTER_* group with no entries.)
A direct-call scan from 0041e600 finds no other start site (00a80000, 00ce1160, 008b2550 / 008b23e0, 00cd5be0,
004ef190, 008df730, 00452930; virtual vf 0x110 sites 004ef3f2, 00ce12df, 00452a69, 00451d56, 009a7767).
With the starts replayed, an abandoned mine's guard variant and a generated army's stack count are taken from the
set-up's own draws (`WorldFacts.MineVariant` / `GeneratedArmy`) as long as no GAP object comes before them in the pass.

**Seer huts / map objectives (worldid5: the argument struct is mapped).** The 0x134-byte record (reader 00adf4f0; the
seer hut's Quest reader 00adae90 lists the same fields): Name +4, CaptionFileRef +0x10, ObscureCaptionFileRef +0x1c,
DescriptionFileRef +0x28, ProgressCommentsFileRef +0x34, Kind +0x40, Parameters +0x44, Timeout +0x50, Holdout +0x54,
CheckDelay +0x58, Dependencies +0x5c, InstantVictory +0x68, TargetGlance +0x6c, Award +0xa0 (0x60 bytes),
TakeContribution +0x100, CanUncomplete, IsInitialyActive, IsInitialyVisible, IsHidden, Ignore, ShowCompleted,
NeedComplete (+0x101..+0x107), StateChangeTrigger +0x108, SoundActivated / Complete / Failed +0x11c / +0x124 / +0x12c.
The CObjective constructor 00c60eb0 does not take the record but the struct 00a32820 builds from it (destructor
004f2ee0; 00a32a00 adds the quest's +0x138 / +0x139 at +0x128 / +0x129):

| argument | record field |
|---|---|
| +0, +0xc, +0x18, +0x24 (strings) | Name, and three texts resolved through 004c7430 (the file refs) |
| +0x30 type | Kind |
| +0x34 (string list) | Parameters |
| +0x40 (string list) | Dependencies |
| +0x4c / +0x4d / +0x4e / +0x4f / +0x50 / +0x51 | InstantVictory / CanUncomplete / IsInitialyActive / IsInitialyVisible / IsHidden / Ignore |
| +0x52 | TakeContribution |
| +0x54 / +0x58 / +0x100 | Timeout / Holdout / CheckDelay |
| +0x5c (list) | ProgressCommentsFileRef |
| +0x68 .. +0x98 | TargetGlance (record +0x6c .. +0x9c) |
| +0x9c / +0x9d | ShowCompleted / NeedComplete |
| +0xa0 (0x60 bytes) | Award |
| +0x104 / +0x10c / +0x114 (+ a byte each) | SoundActivated / SoundComplete / SoundFailed |
| +0x11c (string) | StateChangeTrigger (00a7f120 on record +0x10c) |

The constructor's registrations, in order: the condition = factory vf 0(type, parameters) — the real factory 00b45b30
(vtable 00e7d318, vf 0 = 00b45f10 → 00b45b70: no object for types 0 and 1, one condition object (base 00b44560 → one
registration) for each of 2..0x16; type 9 = 00b45810 on the parameters, not traced); with a condition, one more each for
Timeout ≥ 0 (00b45810), Holdout ≥ 0 (00b45900), CheckDelay ≥ 0 (00b459f0); the award effect (00a7e910 → 00a7e820), always;
with TakeContribution: 00a7ea50(condition vf 0x18, the award effect) — a composite (00a7e950, one registration) only
when vf 0x18 is not null: types 6 (ASSEMBLE_ARMY), 7 (COLLECT_RESOURCES) and 0xe (OBTAIN_ARTIFACT) return themselves
(00b47450), the others 0 (00c98940) and the award effect is kept; the comments: a non-empty ProgressComments list makes
00c60c00 (one registration), an empty one takes the condition's own vf 0x14 (00b461f0: itself, no object); the CTrigger
(00a7f360); the objective (00450480 last). A seer hut's factory is its CCommonObjective (+0x24, vf 0 = 00afbe20): it
makes a real factory for every objective (one registration, dies), asks it for the condition and wraps a condition in a
common one (00afbba0 → 00afbaa0, one registration, whose vf 0xc / 0x14 / 0x18 forward to the wrapped one). So a seer
hut's CObjective is 1 + (type ≥ 2: 2 + the timers) + 1 + (types 6 / 7 / 0xe: 1) + (comments: 1) + 2. The map objectives
(0041ae60 → 00a327a0: a factory of their own per objective) follow the same constructor; map +0x120 is
`ScenarioInformation` (00a0ecb0; the desc's `Objectives` section, Primary / Secondary × Common / PlayerSpecific, is
+0x12c), and they are made after the passes (not modelled).

## What one save file of the original game would verify
A save made by the original game (stock 3.1 or MMH 5.5) **on day 1, before any move**, of a known map (a stock
multiplayer map such as A2M1 or A1M2, default settings, any seed), would give the ground truth for all of the above.
The exe writes the world through the version tracker's pointer serialization (0050beb0), so every reference to a
world object in the file is its int32 id (-2 null, -1 the tracker). From it:
1. **Each map object's id** (object +8) next to its position / type: checks the whole model at once (prefix 92,
   floors 15 + blocks, statics ×4, every class rule) and gives the GAP classes' counts directly (the gap between two
   consecutive objects' ids is the first one's registration count).
2. **The tracker's state**: counter +0x60 (= the next id: the total of all registrations of the setup, including the
   after-pass part), the free stack +0x74..+0x78 (the ids freed at commits 1 and 2, in order: which setup objects
   died), the version number +0x18, its RNG state +0x64 (with the game seed, checks the count of tracker draws).
3. **World +0x50** (the world seed) and the game seed, if stored: checks `ExeHashRandom.WorldSeed`.
4. Per object, the stream results already fixed at load (a dwelling's stock, a mine's guards, an abandoned mine's
   picked guards, a random monster's creature / count, random artifact / treasure picks, a witch hut's skill if it
   is set at load) — each one checks the id plus the stream formula together.
What we would need from the user: the `.sav` file from `profiles\<name>\Saves\` (`save_<n>.sav`) and the map
name; the container format itself (version word, type word 0/4/1/2 — `docs/rules/SAVE.md`) still has to be read
with Ghidra (save writer 007e4d90 / 007e7500), which is the next step once a file exists.
