# Ships, sea travel and water

Implemented in `src/H5.Adventure/Engine/Adventure.Boats.cs`, `Map/TerrainPassability.cs`, `State/BoatState.cs`,
`AI/OriginalAdventureAI.Sea.cs` (engine) and `game/src/Adventure/Water/` (client). Tests:
`tests/H5.Adventure.Tests/BoatTests.cs`. Tools: `h5tool adv-water`, `adv-water-rule`, `adv-water-probe`,
`adv-water-heights`, `adv-boats`.

## Which tiles are sea

The exe's passability map decides (00990800 → 00c0f400; `Map/TerrainPassability.cs`, AUDIT_ADVENTURE "Terrain
passability"): a tile is **sea** (kind 2) when its four level vertices (chunk 7) are 0, or — unless a TT_BIG_WATER
texture layer touches one of its corners (such tiles are impassable "texture lakes") — when the half-tile water mask
(chunk 10) at its centre is above 0x8c. Chunk 15 holes, the map frame, cliffs and the underground rock come first and
make a tile impassable whatever lies under it. (Before: levels 0 or the mask ≥ 200, scored against object entrances.)

## Ships

* Editor ships are `AdvMapBuilding` objects of type `BUILDING_SHIP_GALEON` (`MapObjects/Ship_Galley`,
  `Ship_Galeon`, `Ship_Junk`); at game start they become boats and stop being visitable. Heroes the
  editor put on water board the ship under them. (Previously misread as the "Demolish" creature bank;
  the wreck banks are `BUILDING_DEMOLISH` / `BUILDING_UNKEMPT`.)
* Model by race — exe `FUN_0045a0e0` (town enum → index) feeding `FUN_008dd470` (index → descriptor):
  Haven, Preserve, Academy, Fortress → Galleon; Dungeon, Necropolis, Inferno, Stronghold → Junk;
  no race → Galley.
* Shipyards (map `AdvMapShipyard`, town `TB_SHIPYARD`) build on their slipway = object position +
  `<ShipTile>` (not rotated: 57/64 stock slipways land on water; an editor ship sits exactly on
  A2C2M2's shipyard slipway). Cost 1000 gold + 10 wood (`Text/Interface/Shipyard/description_text`).
  States: deserted (slipway not water), blocked (ship/hero/object on it). Map shipyards offer the
  ship on visit (`PendingChoice "shipyard"`); towns use `BuildShipCmd(townObject)`.
  The exe's `CBuildShipCmd` (vtable 00e0dbf8, execute `FUN_0042de80`) and `CShipsPool` show no pool limit.

## Boarding, sailing, landing (H5_Game.exe 008dce20, 008e0d40, 008e0ed0, 00b4b380, 00b4ec00)

* The step onto the ship (land cost of its water cell) or onto the shore (sea cost 100/141) is paid like
  any step; boarding (008e0d40) and landing (008dbfc0 → 008e0ed0) then set the movement to 0 (00b4b380)
  unless the hero has Snatch (`HERO_SKILL_SNATCH`, 0xa8). With Snatch the route's last step onto a ship,
  or from a ship onto empty land, is free and taken whatever the points (00b4ec00).
* Land heroes may only step onto water to board an empty ship or attack a sailing hero; ships block
  paths like heroes. The ship follows its hero (moves, whirlpools, Instant Travel).
* Sea movement points (exe `FUN_00b4dd40`): base (after a movement speciality) → Week of Flame or Winds
  + base / 2 (`FUN_00bcdc30`) → ×1.5 Navigation (truncated) → ×(1 + 0.25 per Sextant) → +
  `LighthouseMaxSeaMovementBonus` (500) per owned Lighthouse (player +0x13c, ±1 on capture in `FUN_00bca4f0`).

## Spells and objects

* **Vessel of Shalassa** (`SPELL_SUMMON_BOAT`, 4 mana) — exe `FUN_008656e0` case 0x31, check
  `FUN_008652f0`, `FUN_00864f00` (first free adjacent water tile), `FUN_00865230` + `FUN_00864920`
  (nearest empty ship on the floor by squared distance, later ships win ties). Fails with
  `ADVENTURE_SUMMON_BOAT_FAILED` when no ship exists; the mana is spent.
* **Whirlpool** — exe `FUN_0042e0f0` / `FUN_0045abf0`: lowest stack (tier, then base before upgrade,
  first slot on ties) loses (n+1)/2, or (n+1)/4 with `HERO_SKILL_FORTUNATE_ADVENTURER` (skill 0x21);
  a single stack of one creature is spared. (The manual's "rounded down" is rounding up in the exe.)
* **Shipwrecked Footman/Peasant** (`TREASURE_SHIPWRECK`, data MinResource 1/0) — exe `FUN_00a82720`
  with r = 0..99 (FUN_008e7840, min 0): Footman r<20 → 2000 gold, 20–49 minor, 50–94 major, 95–99 relic artifact;
  Peasant r<30 → 500 gold, 30–59 → 1000 gold, 60–94 minor, 95–99 relic. Flotsam and sea chest rules
  in the same function match the existing implementation.

## Battles

Battles at sea (sailing attacker, water tile) use arena-table terrain 6 → `Scenes/CombatArenas/Boat_Arena`.
TODO(exe): shore battles (ship vs land) and the land terrain → arena mapping.

## Client

* Ships: `BoatLayer` builds the stock ship models; a sailing ship is parented to its hero, whose model is
  hidden aboard (TODO(exe): whether the original also shows the hero on deck).
* Sea surface: `SeaSurface` (exe `FUN_00b6df40` patch water at 1.5 with `/_(Material)/dev/ReflectiveWater`, see
  ADVENTURE_RENDER.md); heroes, ships, path markers and water-based objects stand at 1.0 (`SeaSurface.StandLevel`, not traced).
  TODO: coast foam/surf effects (`Effects/Environment/Water/Foam`, `Surf01/02`), the true plane height,
  and the jagged coastline where the plane cuts the terrain.
* Cursors: stock `BoardShip*`, `UnboardShip*`, `ShipMove*`. Shipyard offer from the stock shipyard texts.
* Network views show ships on explored tiles (or carrying an allied hero); boarding/landing events follow
  hero visibility.

## Not done

Town-screen shipyard button (hook: `BuildShipCmd(townObject)` from the town UI), Lighthouse/sea
objects' visuals beyond their models, AI shipyard purchases, ghost-mode at sea.
