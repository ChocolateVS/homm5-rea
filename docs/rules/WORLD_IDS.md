# World object ids (object +8) at a new game

Every per-object hashed stream of the exe (witch hut skill, tree of knowledge price, abandoned mine resource, sphinx
riddle, treasure amounts, spell scroll / wand spells, creature bank rewards, hero income, …) is keyed by the object's
world id, `object +8`. This file is the trace of how those ids are given at a new game (H5_Game.exe 3.1, Ghidra; the
same code serves MMH 5.5, which patches no part of it). The model is `src/H5.Adventure/Engine/WorldIds.cs` (one rule
per construction, each with its exe address); tests `tests/H5.Adventure.Tests/WorldIdsTests.cs`.

**Status: wired for the maps traced to the end** (worldid3, 2026-12-11; ships worldid4). Every map-object class is now traced; the
replay `WorldIds.Compute(map, facts)` takes the game's random picks (random towns, dwellings, monsters, artifacts)
from the set-up and stops only at a construction whose count is still open: a stock abandoned mine (its guard variant
is a tracker draw), a seer hut with an award, a ship (the water test), a hero with an empty army whose generated
stack count depends on its draw, a HERO_CLASS_NONE placeholder hero. A new game of a map traced to the end hands
each object its id before the object's own set-up (`Adventure.SetupObjects`, `AdvState.WorldIds`), and every
per-object hashed stream keys on it (`Adventure.WorldId`); other maps (and older saves) keep the map index.
Coverage at a new game (all players, seed 7; worldid4): MMH 5.5 54 of 70 maps traced to the end (every multiplayer map,
A2C2M2 and SM5 now too: ships); stock 3.1 18 of 41 (A2M1, A2M7, A1M4, A1M9, A1S1, A2M2, A2M4, A2M5, A2M8, A2M10, A2M12,
A2M13, A2C2M2, …). The others stop at an abandoned mine (stock 15: its guard variant is a tracker draw), a town or
prison hero with an empty army (stock 6, MMH 11: the generated counts are tracker draws), a seer hut with an award
(stock 4, MMH 7) — both blocked as below — and A2C3M5 does not start a new game (an index error in the set-up).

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
| Static 00a80000 (passes 1–2) | 4; pass 1 = the statics whose shared has passableTiles (shared +0x78, reader 009ff010: blockedTiles +0x54, holeTiles +0x60, activeTiles +0x6c, passableTiles +0x78), pass 2 the others | TRACED (the reader's base = the shared's base: UNVERIFIED, low risk) |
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
| Seer hut 004f2b50 | 5; with an award: + 2 CCommonObjective, then IInit 004f22e0: per CCommonObjective, per live player set 1..8, a new CObjective (00afba60 → 00afb270 → 00afb530 → 00c61460 → 00c60eb0) | TRACED without an award; with one GAP (the CObjective's parts: condition factory, conditions by SObjective +0x54 / +0x58 / +0x100 ≥ 0, award effect, composite if +0x52, comments if +0x5c list, CTrigger, itself — field mapping open, as the map objectives) |
| Dwelling 009a6a00 (random 0041b9f0) | 11: world +0x58 is 0 during the passes (written only by the world constructors, the game start 00997f60 and the new week 00993bf0 / 009949d0, all needing the moons made after the passes), so init 009a7700 → 009a71f0(0, 1) makes no guards; FIRE_LAKE / REFUGEE_CAMP / ELEMENTAL_CONFLUX: vf 0x110 (no ids) and one raw tracker draw. Random: one dwelling or none (RandomType 1/2/3 → list index 0/1/2, 4..7 and 8 → index 3; race by RndSource, else a world-seed hash) | TRACED |
| Abandoned mine 008b5d60 | 11 + (W = Σ max(weight, 0) > 0: r = T() % W unsigned, the first variant with r < the running sum; its filled slots k < 7, 00b08450) | TRACED; MMH 5.5's shared has no variants (no draw); stock: GAP while the tracker stream is not replayed |
| Town 00cd6bc0 (random 0041b5e0: one or none) | Flagged + (Type ≠ 0 with an Exterior) 3 per Exterior `upgrades` item (stock / MMH: 10, RandomTown 1) + CArmyPlacement + CTrigger + CHeroesFilter; init 00cd79d0: with a live owner the garrison hero (009aae90: the CHero chain with ONE army pass, then set-up vf 0x30: wands + 4 CTriggers), one CCreature per garrison slot with a creature and count > 0 (no cap), the generated army when the hero's army is empty, and when no garrison creature was made in a neutral town one CCreature of TownTypesInfo NeutralCreature (00413550 = table 00f912a0 + 8 + type·0x10c, +0xa0; count 2 × growth — now also in our towns). Tracker draws at the init: mage guild, runes, warcries | TRACED |
| Hero 0041cf10 | nothing when the owner is PLAYER_NONE (the world's list has no player 0) or not in the game (vf 0x6c == 4); else CHero, CRandomGenerator, CKillsCounter, (CKillsCounter + CAvenger with HERO_SKILL_AVENGER), CArmyPlacement, war machines (catapult, then ballista, tent, cart by flag), a CArtifact per artifact, 2 × the army's CCreatures (009aa440 twice), then the map object 008e2640 (base 4 + render pair 008df730); own id = the map object's. No set-up and no generated army on this path (0041cf10 / 0041ce20 / 0041c4b0 / 009aaed0 call neither) | TRACED (HERO_CLASS_NONE placeholders 0041cc60: GAP; "unused slot = vf 0x6c 4" UNVERIFIED) |
| other types | none | — |
| Ghost mode only | a companion object per map object (00c64020), CGhostEnchanted per monster / mine / warren | N/A outside ghost mode |

Indirect calls once assumed to make no ids, now checked one level against the 190 vtable slots that reach 00450480
(worldid3): 0041aad0's floor vf 0xc = 009990d0, world vf 0x40 → groups vf 0, world vf 0x140 → names vf 0x18, world
vf 0x54 = 00995420; 00451f10(0) is the object's own CTrigger; the render helpers' 0x8c / 0xd8 / 0xac / 0x110 (no
CAdvMap* class has a reacher there); 00cd5be0's parameter calls (NDb objects); 00cd1650 (a struct copy); 00c64020's
tail (ghost mode only). Not followed below that level. Still open: the 9 indirect calls of 00451c90 (dwelling init).

### After the passes, before the first commit (ids of later objects; not modelled)
In order (worldid3): regions (map +0xb0: CAdvMapRegion + 3 CTriggers each, 00999040 → 009972e0); CTileGameInfoMap
(1; its per-floor fills make none, one level); a ship per hero on water (0041ad00: world vf 0x88 = +0x5c, the CHero
list in creation order; a hero whose tile game info +8 == 2 gets CAdvMapShip 008e3320 = 11, if a ship shared exists);
reserve heroes 0041c600 (per map player 1..8, per entry of its list +0x34: the CHero chain (009aaed0, or 009aae90 —
which one: UNVERIFIED), set-up vf 0x30 (wands + 4), CHeroArmyRestoreResurrector (1), the generated army); ghost mode
00bc8910 (none outside it); the hero pool fill world vf 0x74 vf 4 = 00ce8220 (map AvailableHeroes +0x2f4, or
HEROES_ANY: every hero not yet in the pool gets a new CHero via 009aafa0 → 009aa5f0 — CHero, CRandomGenerator,
CKillsCounter, (Avenger 2), CArmyPlacement, war machines; no artifacts, army or set-up); start heroes 0041bf80 (no
CHero: pass 1 one raw tracker draw per player seeds pool vf 0x34 = 00ce7f50, Range(draw, 0, n − 1) among the race's
pool heroes; then the generated army, the map object 008e36c0 (4 + 2), a ship (11) on water; town-less players one
more draw % n); the moons (CMoonsSystem 1, world-seed hash); objectives 0041ae60 (one per player i = 1..min(8, N),
N = SObjective records (0x134) at map +0x120: the conditions factory (1, dies), then CObjective: +1 each for
rec[0x15] / [0x16] / [0x40] ≥ 0 (when the condition object is set), award effect 1, composite 1 if byte +0x52, comments
1 if the list rec[0x17..0x18] is not empty, CTrigger 1, the objective 1 — GAP: which XML list map +0x120 is and the
field names); player vf 0x194 (2 fog objects per floor per player, all 8); world vf 0x190 (2); the puzzle map (1, + one
tracker draw % |grails| with a Grail; guard UNVERIFIED); world vf 0 = 00997f60, the game start (sets +0x58, new day
0098f7a0, player vf 0x214, the start trigger = map scripts: GAP). Then commit 1 (0041f58a) frees what died (the
conditions factories, every random artifact's pick, the cleared generated-army creatures) and later ids reuse them.
Hero ids (hero income stream) therefore stay GAP: the start heroes are pool heroes made after the regions.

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
   position draws, the Grail pick; then the game start's scripts (GAP).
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
prisoners' armies, the tavern refill's player picks and the Grail (floor 0 first). A map hero's empty army is not
generated on the exe's path (GAP; ours still fills it from the game RNG, off the tracker).

**Why the draw-dependent counts stay GAP: the render side draws on the tracker too.** 004b6400 → 008b96a0 → 008b8710
(an animated visual's start): when the CAnimatedCreature (CRenderObject +0x2c, made by 008bb580 with the render
object's +0x10 = the tracker) has a model (+0x24) whose animation list is not empty and +0x3c is clear, it draws
T() % min(L, 10000), L = the animation length 008b7f10 (animation vf 0x3c(−1), adjusted by two named markers).
Callers during the passes: the town's Exterior parts (00cd5be0 at 00cd5ff0, after each 00cd7f80 visual), the hero's
render pair 008df730, stands 008b23e0 / 008b2550, statics with AnimSpeed ≠ 100 (00a80000, 00a80170), the ship part
008da670, the special dwellings' vf 0x110 (00ce08b0 — not draw-free as assumed before), 00ce4530, 008dbfc0, 008dc9b0,
008dffd0, 00ccf320, 00bc84c0. Replaying them needs each visual's animation (Granny) length and the exact conditions,
not traced; until then the stream past the first animated visual is not the exe's, so `MineVariant` and the generated
armies' counts are not taken from it. (A direct-call scan from 0041e600, 816 functions, found no other "object +0x10 →
vf 0x20" site than 004ee750, 009a6040 and 008b8710; sites through world vf 0x94 / 0x98 or passed arguments are the known
ones above.)

**Seer huts / map objectives (open).** The 0x134-byte objective record (reader 00adf4f0; the seer hut's Quest reader
00adae90 lists the same fields): Name +4, CaptionFileRef +0x10, ObscureCaptionFileRef +0x1c, DescriptionFileRef +0x28,
ProgressCommentsFileRef +0x34, Kind +0x40, Parameters +0x44, Timeout +0x50, Holdout +0x54, CheckDelay +0x58,
Dependencies +0x5c, InstantVictory +0x68, TargetGlance +0x6c, Award +0xa0 (0x60 bytes), TakeContribution +0x100,
CanUncomplete, IsInitialyActive, IsInitialyVisible, IsHidden, Ignore, ShowCompleted, NeedComplete (+0x101..+0x107),
StateChangeTrigger +0x108, SoundActivated / Complete / Failed +0x11c / +0x124 / +0x12c. The CObjective constructor
00c60eb0 reads its argument as type = [0xc], parameters at +0x34 (factory vf 0(type, arg + 0x34)), conditions for
[0x15] / [0x16] / [0x40] ≥ 0, composite for byte +0x52, the list [0x17]..[0x18], the award copy [0x28..0x3f]: the award
matches the record at +0xa0 but the type does not (+0x30 lies in DescriptionFileRef), so its argument is another
struct (built by 00a327a0 for the map objectives, by 00afb530 for the seer hut) — not mapped yet.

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
