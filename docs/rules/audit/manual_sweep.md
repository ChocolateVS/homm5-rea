# Manual / guess sweep (2026-12-16, advmanual)

Every comment in `src/` and `game/src/` (base 896ab11c, line numbers there) matching `manual|wiki|heroescommunity|forum|guess|approx|assume|probably|TODO|invented`.
Outcome: **FIXED** (changed to the exe), **MATCH** (the exe agrees / already cited; comment re-cited where it named the manual), **GAP** (not traced; the comment says so), **N/A** (the word is not a rule source).
No hit matched `wiki`, `heroescommunity`, `forum` or `probably`.
Totals: 5 FIXED, 50 GAP, 34 MATCH, 28 N/A (117 hits).

| Site | Outcome | Evidence / note |
|---|---|---|
| `src/H5.Adventure/AI/OriginalAdventureAI.cs:242` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:7` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:26` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:43` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:49` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:50` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:93` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:95` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:96` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Grail.cs:161` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/AI/OriginalAdventureAI.Values.cs:222` | N/A | "guess" is the AI's grail guess (00bc6530), not a rule source. |
| `src/H5.Adventure/Data/AdventureDb.cs:45` | MATCH | DevLevelNeeded: build check 00cd6a90 (town_points) against town vf 0x78 = 00cd2120 (AUDIT_TOWN "Town level / town points"); comment re-cited. |
| `src/H5.Adventure/Data/AdventureDb.cs:53` | MATCH | special perks by class prerequisites: perk unlock 00876160 → 008766a0 → 00875b30 / 00875a40 (AUDIT_TOWN "Perk unlock"); comment re-cited. |
| `src/H5.Adventure/Data/AdventureDb.cs:546` | FIXED | bank record lookup 009cc570 (building type → RPGStats CreatureBanks field): NAGA_BANK → BankMagiVault confirmed; BUILDING_NAGA_TEMPLE → BankNagaTemple added (MMH 5.5 Cyclops Stockpile). AUDIT_ADVENTURE "Creature bank record by building type". |
| `src/H5.Adventure/Engine/Adventure.ArcaneForge.cs:276` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Avenger.cs:36` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.cs:289` | FIXED | `NivalFloor` (ceil(x) − 1) had no caller; removed. Float→int conversions are X87 chop (X87.cs). |
| `src/H5.Adventure/Engine/Adventure.MapBuildings.cs:33` | FIXED | Cartographer cost default: ctor 004b9330 copies the instance Cost with no default → 0 (was 1000). AUDIT_ADVENTURE "Cartographer price without a Cost". |
| `src/H5.Adventure/Engine/Adventure.MapBuildings.cs:251` | FIXED | War Machine Factory: record gold only (00cd3f50 without a town, CBuyWarMachineCmd 004f4d10 / 00423c20); was the whole Cost. AUDIT_ADVENTURE "War Machine Factory price". |
| `src/H5.Adventure/Engine/Adventure.MapBuildings.cs:353` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Market.cs:37` | MATCH | Trading Post count 3: 005a5d90 → 0062d770 at 005a7d3e (AUDIT_ADVENTURE "Trading Post rate"); comment re-cited. |
| `src/H5.Adventure/Engine/Adventure.Move.cs:97` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Objectives.cs:281` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Adventure/Engine/Adventure.Objectives.cs:295` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Adventure/Engine/Adventure.Objectives.cs:558` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Adventure/Engine/Adventure.ObjectTooltip.cs:140` | GAP | "assumed": the first-check vfunc of 00b01390 is not decoded; unchanged. |
| `src/H5.Adventure/Engine/Adventure.SeerHut.cs:19` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Adventure/Engine/Adventure.SeerHut.cs:70` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.SeerHut.cs:221` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.SeerHut.cs:367` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Siege.cs:9` | GAP | town combat bonuses (`TownBonuses`) still untraced; header now says so. AUDIT_COMBAT "Town combat bonuses" GAP (noted: TownBonus 10 / 11 / 16 / 17 unhandled). |
| `src/H5.Adventure/Engine/Adventure.Siege.cs:26` | FIXED | town level factor = town vf 0x74 = 00cd21c0: min(Σ level, Σ max) / Σ max, chopped FDIV, 0 without records; was a double division with level ≥ 1. AUDIT_ADVENTURE "Siege: town level factor". |
| `src/H5.Adventure/Engine/Adventure.Simultaneous.cs:225` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Spells.cs:10` | MATCH | adventure spells re-cited to 008652f0 / 008656e0 (cases 0x31 / 0x32 / 0x33 / 0xea); Town Portal: no boat (vf 0x24), movement 0 (vf 0x100(0)). |
| `src/H5.Adventure/Engine/Adventure.Spells.cs:13` | MATCH | Instant Travel 008652f0 case 0x32 (already ported); the "was" note removed. |
| `src/H5.Adventure/Engine/Adventure.Spells.cs:19` | MATCH | TODO resolved: the movement test refuses in the can-cast check (0x32 half day, 0xea 00864830; Town Portal none); "nearest" is 00ccf6e0 (PortalTown). The legacy one-step summon replay path keeps its own pick: GAP row "Summon Creatures: legacy one-step command". |
| `src/H5.Adventure/Engine/Adventure.Town.cs:54` | MATCH | town capture gives no experience (00cd1010 → 004530e0); the manual aside removed. |
| `src/H5.Adventure/Engine/Adventure.Town.cs:611` | MATCH | history note: the invented behaviour was already replaced by the exe's (address in the same comment). |
| `src/H5.Adventure/Engine/Adventure.TownSpecials.cs:319` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Visit.cs:8` | MATCH | file header only: now points to the visit dispatch 00b02740 and per-rule citations. |
| `src/H5.Adventure/Engine/Adventure.Visit.cs:9` | MATCH | same header. |
| `src/H5.Adventure/Engine/Adventure.Visit.cs:10` | MATCH | same header (TODO(exe) markers stay per rule). |
| `src/H5.Adventure/Engine/Adventure.Visit.cs:489` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/Adventure.Visit.cs:811` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Engine/WorldIds.cs:252` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Adventure/Map/AdvMap.cs:22` | MATCH | `TerrainClass` is a label; movement / sailing read the exe passability tile (TerrainPassability: 00990800, 00c0f070 / 00c0f0a0, kind +8). Comment re-cited. |
| `src/H5.Adventure/Map/MapLoader.cs:645` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Adventure/Map/SharedCatalog.cs:137` | MATCH | same: `Classify` labels types.xml TerrainType names; rules use TerrainPassability. |
| `src/H5.Adventure/State/AdvState.cs:437` | MATCH | next-battle morale / luck: hero vf 0x200 / 0x330, 00b02740 (FUN_00af9a10), cases 0x76 / 0x77 (AUDIT_ADVENTURE rows 301 / 325). |
| `src/H5.Adventure/State/AdvState.cs:525` | MATCH | level-up offer 00b52810 (AUDIT_TOWN "Offer composition"). |
| `src/H5.Adventure/State/AdvState.cs:612` | MATCH | town level = town vf 0x78 = 00cd2120 (AUDIT_TOWN "Town level / town points"). |
| `src/H5.AdvNet/GhostMode.cs:48` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.AdvNet/GhostMode.cs:478` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.AdvNet/ViewFilter.cs:23` | N/A | "approximate" names the original's army size bands (Few, Several …), not an approximation of ours. |
| `src/H5.AdvNet/ViewFilter.cs:31` | N/A | same. |
| `src/H5.Combat/Battle.Abilities.cs:448` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `src/H5.Combat/Battle.Abilities2.cs:6` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `src/H5.Combat/Battle.Abilities3.cs:227` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `src/H5.Combat/Battle.Attack.cs:226` | MATCH | the rule cites its exe address in the same comment; the manual is a historical / cross reference. |
| `src/H5.Combat/Battle.Queries.cs:11` | GAP | an approximation / assumption, declared in place; not traced. |
| `src/H5.Combat/Battle.SpellAudit.cs:96` | MATCH | explains the exe's single-precision float result (x87 chop), not a manual rule. |
| `src/H5.Combat/Battle.Spells.cs:6` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `src/H5.Combat/Battle.Spells.cs:1210` | MATCH | the rule cites its exe address in the same comment; the manual is a historical / cross reference. |
| `src/H5.Combat/Battle.Stats.cs:152` | MATCH | history note of the native-terrain rule (00af1380, commit 896ab11c). |
| `src/H5.Combat/Battle.Stats.cs:591` | MATCH | the rule cites its exe address in the same comment; the manual is a historical / cross reference. |
| `src/H5.Combat/Siege.cs:196` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `src/H5.Combat/Siege.cs:401` | N/A | word use (manual control / code detail), not a rule source. |
| `src/H5.Combat/State.cs:300` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `src/H5.Core/Data/Definitions.cs:44` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `src/H5.Core/IO/PakArchive.cs:102` | N/A | word use (manual control / code detail), not a rule source. |
| `src/H5.Net/Transport/UdpHost.cs:65` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Rmg/RmgGenerator.cs:272` | GAP | declared untraced (TODO); unchanged. |
| `src/H5.Scripting/Api/AdvApi.Core.cs:293` | N/A | "manual" is the objective kind / an API name, not a source. |
| `src/H5.Scripting/Api/AdvApi.Heroes.cs:576` | GAP | approximation of hero vf 0x18c = 00b4e510 kept. Traced here: vf 0x188 = 00b4f150 lists the entries of hero +0x90 that 008753a0 calls perks, and 00b4e510 is true when the perk is in that list with kind 0 — what +0x90 holds is not traced yet. |
| `src/H5.Scripting/Api/AdvApi.Heroes.cs:597` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/AdvCamera.cs:68` | N/A | word use (manual control / code detail), not a rule source. |
| `game/src/Adventure/AdvColors.cs:9` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/AdventureScreen.cs:564` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Adventure/AdventureScreen.cs:984` | N/A | "manual" is the objective kind / an API name, not a source. |
| `game/src/Adventure/AdventureScreen.cs:1545` | MATCH | history note: the invented behaviour was already replaced by the exe's (address in the same comment). |
| `game/src/Adventure/AdvWorld.cs:702` | N/A | word use (manual control / code detail), not a rule source. |
| `game/src/Adventure/MissionBoxScreen.cs:283` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/MissionBoxScreen.cs:445` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/PuzzleMapScreen.cs:18` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/SacrificeAltarScreen.cs:52` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Adventure/Water/BoatLayer.cs:15` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Arena/ArenaGrid.cs:57` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Arena/ArenaScene.cs:263` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Arena/ArenaScene.cs:264` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Arena/ArenaScene.cs:278` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Arena/ArenaScene.cs:285` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `game/src/Combat/CombatCamera.cs:55` | GAP | an approximation / assumption, declared in place; not traced. |
| `game/src/Combat/CombatHud.cs:964` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Combat/CombatLogText.cs:170` | MATCH | history note: the invented behaviour was already replaced by the exe's (address in the same comment). |
| `game/src/Combat/CombatScreen.cs:2186` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Combat/CombatScreen.cs:2700` | N/A | word use (manual control / code detail), not a rule source. |
| `game/src/Combat/CombatScreen.cs:2888` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `game/src/Combat/CombatSession.cs:81` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Combat/CreatureTooltip.cs:12` | MATCH | the rule cites its exe address in the same comment; the manual is a historical / cross reference. |
| `game/src/Combat/SpellBook3D.cs:331` | N/A | history note on rendering ("guessed sun" replaced), not a rule source. |
| `game/src/Effects/EffectPlayer.cs:296` | N/A | word use (manual control / code detail), not a rule source. |
| `game/src/Input/AdventureScreen.Input.cs:14` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `game/src/Input/AdventureScreen.Input.cs:109` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/AdventureScreen.Input.cs:171` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/AdventureScreen.Input.cs:173` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/AdventureScreen.Input.cs:176` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/AdvHud.Input.cs:10` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `game/src/Input/AdvTooltip.cs:13` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/CreatureInfoWindow.cs:9` | GAP | cites only the manual / screenshots; not traced in this sweep (outside the adventure rules scope or UI layout). |
| `game/src/Input/HeroScreen.Input.cs:11` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
| `game/src/Input/TownScreen.Input.cs:14` | MATCH | the rule cites its exe address in the same comment; the manual is a historical / cross reference. |
| `game/src/Render/ModelBuilder.cs:183` | GAP | an approximation / assumption, declared in place; not traced. |
| `game/src/Town/ArcaneForgeScreen.cs:28` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Town/FavoredEnemyScreen.cs:34` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Town/FavoredEnemyScreen.cs:58` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Town/SacrificeScreen.cs:34` | GAP | declared untraced (TODO); unchanged. |
| `game/src/Town/TownUi.cs:152` | MATCH | the exe address is cited in the same comment block; the manual is a cross reference / history note. |
