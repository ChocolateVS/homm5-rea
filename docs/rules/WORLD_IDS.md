# World object ids (object +8) at a new game

Every per-object hashed stream of the exe (witch hut skill, tree of knowledge price, abandoned mine resource, sphinx
riddle, treasure amounts, spell scroll / wand spells, creature bank rewards, hero income, …) is keyed by the object's
world id, `object +8`. This file is the trace of how those ids are given at a new game (H5_Game.exe 3.1, Ghidra; the
same code serves MMH 5.5, which patches no part of it). The model is `src/H5.Adventure/Engine/WorldIds.cs` (one rule
per construction, each with its exe address); tests `tests/H5.Adventure.Tests/WorldIdsTests.cs`.

**Status: not wired.** The prefix up to the map objects is traced exactly (map-independent part + floors), and most
map-object classes are traced, but towns, map heroes, seer huts, dwellings, abandoned mines, random artifacts and
ships still have untraced counts, and every real map has one of them early in its object list (A2M1 stops at its
object #98, A1M2 at #66, A2M7 / A2M11 at their first object). An id after such an object is unknown, so the
per-object streams keep the map index (`o.Index`) for now.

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
| Static 00a80000 (passes 1–2) | 4 | TRACED (own id not given: which statics are in pass 1 is not identified, only the total matters for pass 3) |
| HillFort, Sphinx, Cartographer, Shipyard, Shrine, Tent, Sign; Treasure (a TREASURE_RANDOM picks one treasure first, 0041b350) | 5 | TRACED |
| Building: Sanctuary, teleports (SUBTERRA_GATE, MONOLITH_*, WHIRLPOOL), Tavern, Black Market, Spell Shop, every other type (witch hut, tree of knowledge …) | 5 | TRACED (market / shop stock is not made at load: 009ce1e0) |
| Building: creature banks (CRYPT, CYCLOPS_STOCKPILE, NAGA_BANK, PYRAMID, DRAGON_UTOPIA, DEMOLISH, UNKEMPT, DWARVEN_TREASURE, BLOOD_TEMPLE, TREANT_THICKET, GARGOYLE_STONEVAULT, SUNKEN_TEMPLE, NAGA_TEMPLE) 009cc7e0 | 6 (second CTrigger 009cca54; guards not made at load) | TRACED |
| Building: LIGHTHOUSE, DEN_OF_THIEVES 00bca960 | 11 | TRACED |
| Building: SHIP_GALEON 008e3130 | 11 on water, 0 on land ("Remove ship on land") | GAP in the model (tile test 00c0f400 not modelled) |
| Mine 00b09000, Garrison 00ca4ae0, Dwarven Warren 00457be0 | 11 + one CCreature per filled slot among the first 7 raw `armySlots` (init 00b08a60 / 00ca4980 / 004578b0 → 00b08450 → 004bd4d0) | TRACED (no CArmy object; CGhostEnchanted only in ghost mode) |
| Monster 004effd0 (random: 0041ca20 picks the creature first) | 5 + min(7, creature + raw AdditionalStacks items, empty items included) CCreatures (004f0656) + a render pair (004ef190) when the first stack is a live creature | TRACED |
| Artifact, ARTF_RANDOM_SPECIFIC | 5 + CArtifact (init 004ec660) + CArtifactCastingSource for WAND_OF_X (00ca7ce0) | TRACED |
| Artifact, random (0041bc30) | a pick CArtifact first (dropped, its id dies), then the object | GAP (the pick can be WAND_OF_X, ARTF_CLASS_MAJOR, which adds an id) |
| Stand 008b28d0 | 4 + 3 × (StandShared States + 1) (008b2550, 008b23e0) | TRACED |
| Prison 00455ea0 | 5; + a hero (009aaed0) when RandomHero is 0 and a PrisonedHero is set | hero part GAP (see heroes) |
| Seer hut 004f2b50 | 5 + 2 CCommonObjective when the award is not AWARD_NONE | GAP (init 004f22e0: 12 unresolved vcalls) |
| Dwelling 009a6a00 (random 0041b9f0) | 11; guards (DwellingShared "guards") when world +0x58's low byte is set (009a71f0) | GAP (+0x58 is 0 from the world constructor; no other writer before the passes excluded; random dwellings not modelled) |
| Abandoned mine 008b5d60 | 11 + the creatures of one guard variant picked by a tracker draw (008b59d0) | GAP (depends on the tracker stream) |
| Town 00cd6bc0 (random 0041b5e0) | Flagged + per Exterior `upgrades` entry (render pair + visual) + CArmyPlacement + CTrigger + CHeroesFilter; init 00cd79d0: a hero if any, garrison creatures, else (neutral) one default creature | GAP (Exterior upgrades not parsed; the default record 00413550 not traced) |
| Hero 0041cf10 | CHero, CRandomGenerator, CKillsCounter, (CKillsCounter + CAvenger with Avenger skill), CArmyPlacement, war machines (catapult, ballista, tent, cart), a CArtifact per artifact, 2 × the army's CCreatures (009aa440 twice), a generated army if empty (00b57de0), then the map object 008e2640 (base 4 + render pair 008df730) | GAP (wand charge objects: where hero set-up vf 0x2c / 0x30 runs at a new game is not found; generated army draws) |
| other types | none | — |
| Ghost mode only | a companion object per map object (00c64020), CGhostEnchanted per monster / mine / warren | N/A outside ghost mode |

Unresolved indirect calls that are assumed (not proved) to make no ids: the name registration 00451f10 vf 8,
vcalls 0xd8 / 0xac inside the render helpers, 00cd5be0's parameter vcalls, the town constructor's 00cd1650, the
tail call 00c64020 → floor list vf 0xc.

### After the passes, before the first commit (ids of later objects; not modelled)
Regions (map +0xb0, per region CAdvMapRegion + 3 CTriggers, 00999040 → 009972e0); CTileGameInfoMap (00bcc6e0;
per-floor calls GAP); a ship per hero on water (0041ad00, list identity UNVERIFIED); reserve heroes 0041c600 (hero
rule + CHeroArmyRestoreResurrector); ghost mode 00bc8910; start heroes 0041bf80 (GAP); the moons 0041bdd0 → world
vf 0x30 → CMoonsSystem 005093d0 (sub-objects unchecked); objectives 0041ae60 (per objective a temporary conditions
factory, which dies, + CObjective with branch-dependent sub-objects: GAP); player vf 0x194 (00501150 per floor);
world vf 0x190 (CPlayersStatsAccumulator, CMissionResultsLogger); world vf 0x10c (CPuzzleMap); world vf 0
00997f60 (game start: scripts, new day: GAP). Then commit 1 (0041f58a) frees what died (at least the conditions
factory and every random artifact's pick), and later ids reuse them.

### Tracker draws on the way (vf 0x20 = 0050bcf0; not ids, but they set the tracker stream)
The world seed (00997bee, the first draw: `ExeHashRandom.WorldSeed`); one per used player slot with a random race
(00c9fc00, % list size); one per player for a random start town (00c9f9dc); random monsters (0041ca20: two),
random treasures (0041b350), random towns (0041b5e0), abandoned mine guards (008b59d0), some dwellings (009a71f0
for FIRE_LAKE / REFUGEE_CAMP / ELEMENTAL_CONFLUX).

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
