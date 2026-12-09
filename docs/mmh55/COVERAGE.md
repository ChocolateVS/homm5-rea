# MMH 5.5 feature coverage (2026-12-02)

What MMH55 RC 19e adds or changes (INVENTORY.md), how it does it, and whether H5Reborn has it. Target = the user's
`bin/H5_Game_PEST.exe` (stock 3.1 engine + PEST + MMH55 data and Lua, no MMH55 DLL; PLAN.md §0); DLL-only features are
listed as **out of scope** (optional modes at most).

Status: **OK** = present and working (evidence given); **PART** = present, some branches unverified or a residual gap;
**GAP** = missing / not working; **N/A** = DLL- or QAI-only, not part of the target (not reproduced unless noted).
Evidence: **T** test (name), **P** `h5tool mmh55-touch` probe (below), **S** `script-run` / `map-sweep` sweeps
(SCRIPTS.md §5), **G** off-screen game run (hidden desktop, screenshot checked), **D** doc ledger with exe addresses.

## Summary

| Area | OK | PART | GAP | N/A |
|---|---|---|---|---|
| Startup / options | 4 | 0 | 0 | 4 |
| Data (rules, creatures, spells, artifacts, heroes, towns, RMG, UI) | 10 | 1 | 0 | 0 |
| Script host and Lua engine | 9 | 2 | 0 | 1 |
| Scripted adventure objects (H55-AdvMap handlers) | 40 | 0 | 0 | 0 |
| Script systems (H55-Core / H55-Combat) | 11 | 4 | 0 | 0 |
| AI | 4 | 0 | 1 | 1 |
| Multiplayer | 6 | 0 | 0 | 1 |
| **Total** | **84** | **7** | **1** | **7** |

Second pass (2026-12-02, was 69 / 14 / 7 / 7 — the multiplayer GAPs there were already fixed by 2b961b9): DDS headers, console cheats, the five unreached handlers, duel mode, artifact sets, script skills and the AI cheat bonus now tested or fixed; Script host PART = script time, the callback numbers (below). First pass — fixed: (1) every object MMH55 takes over and then hands back to the engine (dwellings, Hill Forts,
markets, Spell Shops, Sacrificial Altars, Astrologers, Memory Mentors, mines, banks' default visits…) opened no window
and showed no message in the game client — the script-made visit was played as "nobody's"; (2) an optional
"MMH 5.5 scripts on every map" switch (MMH55_Utility's RemoveMapScriptCheck) for hot-seat and network games;
(3) `h5tool mmh55-touch` and MMH55's ARMG demo maps (`Maps/RMG/<guid>`) reachable by `--adventure=` / h5tool.

## 1. Startup and options

| Feature | How MMH55 does it | H5Reborn | Evidence |
|---|---|---|---|
| Choose TotE 3.1 or MMH 5.5 | separate installs / exes | OK: startup choice, 5.5 default when installed | commit d352072, INVENTORY §8 |
| 34 player settings (Town Gate, Town Conversion, Governance, Mine Control, Dimension Doors, AICheatMode, mixed stacks, stack size, banks, potions, duel …) | globals in `scripts/H55-Settings.lua`, edited by MMH55_Utility into MMH55-Settings.pak | OK: Options → "MMH 5.5 (1/2), (2/2)", per profile, host's values in network/hot-seat | OPTIONS.md §2/§4, T `Mmh55SettingsTests`, `Mmh55FeatureTests` (8 settings), S sweep 32 settings × 2 maps |
| PEST simultaneous turns (permanent) | exe byte patch | OK | SIMULTANEOUS.md §7, `PestSimultaneousPolicy` |
| Scripts on maps without a map script in multiplayer / hot-seat | 55u.dll `RemoveMapScriptCheck` (MMH55_Utility only) | OK (optional, off = PEST): Options → Game → "MMH 5.5 scripts on every map" | T `NetScriptsOnEveryMapTests`; G options screenshot |
| Lobby options EE_* (Hidden Artifacts, 8 skills, Taxes, Hall of Decision, AI discount, Lookahead, Neutral Champions) | 55.dll (MMH55.exe) | N/A | OPTIONS.md §1 |
| Casual / aggressive / defensive AI lobby modes | 55.dll | N/A | OPTIONS.md §1 |
| MMH55Stats.xml feature blocks (55 groups: battlefield 14×12, 8 skills, level 99, mass spells, tower damage …) | 55.dll / 55u.dll | N/A | dll_patches_55u.txt, PLAN W3/W4 |
| Combat scripts in multiplayer / hot-seat | 55u.dll `MultiplayerCombatScripts` | N/A (stock: single player only; MATCH) | SCRIPTS.md §1 Combat |

## 2. Data

| Feature | How | H5Reborn | Evidence |
|---|---|---|---|
| Pak mounting, newest-entry override, UserMODs h5u | stock loader | OK | INVENTORY §4, `PakLoadOrderTests` |
| Creature rebalance (179 overrides), abilities | MMH55-Index xdbs | OK (data driven) | W1_DATA.md, db-check |
| 820 placeholder creatures, SANC_* | Frame types.xml beyond the stock 180-slot table | OK: never in pools (stock exe never reaches them) | W1_DATA §2, `StockTablesTests` |
| 26 new spells, 99 new artifacts, 16 new hero classes | enum/table growth; stock tables stay 353 / 97 / 9 | PART: pools stock-sized (MATCH); direct references load MMH55 data where the exe reads out of bounds | W1_DATA §1 (GAP: no faithful behaviour exists) |
| Heroes (+85), town specialisations, buildings, DefaultStats (6420 changes) | data | OK | W1_DATA, db-check 0 warnings |
| 94 RMG templates | MMH55-Templates.pak | OK (stock generator) | PLAN W5: 465 runs, 0 failures |
| ARMG demo maps (35, UserMODs) | `Maps/RMG/<guid>` with map tags | OK: listed by the custom-game map-tag scan; now also `--adventure=Maps/RMG/<guid>` / h5tool | AUDIT_CAMPAIGN "Listed maps", P (4 maps) |
| Campaign / single-mission maps, dialogs, cutscenes | Cam/SPMaps h5u | OK | map-sweep: 117 maps, no crash/hang/stuck |
| UI (805 files), Skillwheel/Creaturepedia docs, HD textures, texts | paks | OK (load and render) | W1 §7 smoke; G dwelling window uses MMH55's HireCreatures layout |
| Data errors MMH55 ships (Kujin.xdb, AdventureScreen-Heavy) | — | OK (tolerant reader) | INVENTORY §5 |
| DDS textures rejected by Godot | — | OK — **fixed**: four MMH55-Data.pak textures (Jhora 0.dds and Body/0.dds, Anwen Hands/0.dds, Spell_MyTownPortal.dds; DXT1/DXT3 128×128) set DDSD_LINEARSIZE with size 0, which D3DX ignores and Godot refused (they fell back to the slow software decoder); the header is corrected before Godot reads it | T `FixesAWrongLinearSizeInACompressedHeader`, `EveryCompressedHeaderPassesGodotsLinearSizeCheckAfterTheFix` |

## 3. Script host and Lua engine

| Feature | How | H5Reborn | Evidence |
|---|---|---|---|
| advmap-startup → H55-Core/AdvMap on every single-player map | exe adventure controller 006089a0 | OK | SCRIPTS §1, S 115/117 maps |
| Network/hot-seat: only maps with a MapScript (ARMG demo maps have one) | 00992d00 | OK (MATCH) + optional switch (§1) | SCRIPTS §1, T |
| Generated (RMG) maps: the H55 scripts | the exe writes the generated map to RMGTemp/CurrentMap/map.xdb with an empty `<MapScript/>` (0x0090cb00) and starts it like any map: single player advmap-startup.lua runs (controller, no MapScript check), GetMapDataPath = "/RMGTemp/CurrentMap/" so H55_GetMapType → "RMG" (the RMG-only rules: H55-AdvMap 1029, H55-Core 5215, duel detection …); network / hot seat need a MapScript, so none (unless MMH55_Utility's switch) | OK — **fixed** 2026-12-09: a generated map had no map files, so the game client's script host failed to start and the network host skipped it — no H55 feature on any generated map. Now `MapFiles.Generated` (the exe's path) in single player, hot seat (with the switch), network (with the switch; host runs them, peers get the state), new and reloaded games | T `GeneratedMapScriptsTests` (2: path, network game with the switch 3 days in step, save / reload), `Mmh55RmgMapTests` (5, through `MapFiles.Generated`); S `map-sweep --rmg=12` 12/12 "H55 RMG", 0 own errors; `--mode=hotseat|network --every-map` 4/4 "H55 RMG"; G generated map in the game client (AUDIT_RMG "Generated map path and scripts") |
| Combat scripts (H55-Combat C55_*) on the combat screen, single player | 0054c2f0 | OK | SCRIPTS §1, T `CombatScriptTests` |
| Lua 4 VM quirks (hash order, nil keys, GC timing, CONCAT) | exe VM | OK | SCRIPTS §2 |
| Natives MMH55 calls (213), 16 formerly missing AI/hiring natives | stock natives | OK (24 MATCH, 182 FIXED, 11 GAP-only rows) | SCRIPTS §6 |
| Script time (200 ms segments), AI-turn segments | scheduler | PART (AI turn wall-clock not reproducible) | SCRIPTS §3 |
| Script dialogs (MessageBox/QuestionBox, flying signs) | natives → IAdventureMap vf 0x2c / 0x30 → world 00993210 (CScriptDialogEntry_QuestionBox 0099b450) → 00a7d2c0 | PART (callbacks get no arguments, §8.1); OK single player; network: **fixed** — each box goes to the human players its filter names (0098f440: bit mask, −1 − team, 0 = all), computer players drop it (004e6d30), each answer runs the callback on the host (CRunScriptCallbackCmd 0060d130 / 0042a7a0), the others keep playing | ScriptUiBridge; `ScriptDialogRouter`, T `ScriptDialogTests` |
| Script-made visits (`MakeHeroInteractWithObject`) show the object's windows for the hero's owner | hero vf 0x74 interaction (0x005d2220) | OK — **fixed in this pass** | T `ScriptedDwellingVisitIsPlayedForTheHerosOwner`; G dwelling recruit window on 5.5 (before: none) |
| `OverrideObjectTooltipNameAndDescription` (Casino, Mana Observatory, Potion Shop, supply-network owner) | native 005e74e0 → COverrideObjectTooltipNameAndDescriptionCmd (005e9ea0, execute 0042a710: object vf 0x138 / 0x13c → +0x94 / +0xa0), read by the tooltip name 00ce1730 / description 00ce1820 | OK — **fixed**: kept in the game state (saves, every peer's view), shown by the map tooltip; producers with their own description (abandoned mine, garrison, captured warren) keep it | SCRIPTS §6, T `ScriptTooltipOverrideIsShownAndSaved` |
| Town screen script (town-startup.lua) | CTownScreen engine | N/A for MMH55 (its HeroHired/CreatureHired are no-ops) | SCRIPTS §1 |
| Console commands (`@H55_FixAI()`, `H55_NoFog`, `H55_Log` …) | dev console: action show_console (0x00669f50; no stock key: bind one, e.g. ``bind show_console '`'`` in input_a2.cfg) while dev_console_password = schwinge-des-todes (MMH55 sets it at start, "disabled" on maps with 2+ humans) | OK — **added**: `Ui.ConsoleWindow` (UI/Console xdb colours, 240 px slide in 100 ms, history / scroll keys of input_a2.cfg), `GameConsole`: '@' → the map script (stream 1), '#' / '$' streams (not identified: no effect), setvar / alias / help / bind / unbind / bindsection, variables print `NAME string = '…' float = '…'`, unknown names the exe's message; autoexec_a2.cfg setvar lines read at start; script prints in the buffer; game_writelog → console.txt (user dir). **Cheats added** (e93cb35): the adventure screen's commands of 0059c580 while an adventure screen is up — enable_cheats (banned in network / hot-seat), add_army, add_money / add_gold / clear_money (set the purse, as the exe), advance_time, add_exp, show_player_money, add_skill, add_all_spells, set_hero_luck_morale, add_energy — as engine commands, with the exe's texts and colours. '#' / '$' traced: nothing in the exe reads streams 0 / 0x15 (only 1 and 3), so no effect is the faithful result as far as traced. Remaining: show_hero_mp and the UI-internal commands (unlearn_skill, caravan, ghost_* …) | T `GameConsoleTests`, `FixAiFromTheConsole`, `GameConsoleCheatsTests` (10) |

## 4. Scripted adventure objects (H55-AdvMap.lua, OBJECT_TOUCH handlers)

`h5tool mmh55-touch <map>` (H5_GAME_DIR = 5.5) starts the map single player with the scripts, gives the human hero a strong
army, then for up to 3 objects per handler puts the hero on the object's entrance and visits it like a walk (MoveHeroCmd
to the hero's tile → disabled object → OBJECT_TOUCH), answers every script question "yes", resolves battles by quick
combat and reports errors and changed hero / resource / owner fields. Run on A1SM1, A2S1, A1M9, A2M1, user L_I4_RMG_Map_001
and ARMG demo maps 073B2593, 0894BDC6, 5BBFBEE3, C7E67E4C: **0 script errors of ours in every handler**; every handler had
its expected kind of effect (or none where it depends on an artifact set the hero lacks, e.g. Black Market / Astrologer /
Spell Shop / Sacrificial Altar / Memory Mentor offers, which then fall back to the stock visit).

| Handler (object) | Seen on | Effect observed |
|---|---|---|
| H55_MineVisit (mines, Mine Control) | all | captured (owner) |
| H55_T1..T4DwellingVisit (dwelling conversion) | all | captured; recruit window (G) |
| H55_BankVisit (Crypt, vaults, Dragon Utopia … 15 bank kinds, timers) | all | battle, loot, experience |
| H55_StockpileVisit / H55_UtopiaVisit | A2M1, RMG | battle, resources, artifacts |
| H55_WindmillVisit / H55_WaterwheelVisit / H55_MysticalGardenVisit (supply network) | all | resources / supply ownership |
| H55_SiegeWorkshopVisit | all | gold paid, war machine |
| H55_WitchVisit | all | skill learned |
| H55_SanctuaryVisit / H55_FSanctuaryVisit / H55_ArkathVisit | MP, RMG | army / move / battle bonus |
| H55_FaerieVisit / H55_IdolVisit / H55_FountainFortuneVisit / H55_RegularTempleVisit | all | luck / morale / mana |
| H55_RObservatoryVisit (Mana Observatories) | RMG | mana refill |
| H55_SkeletonVisit / H55_WagonVisit (Moon Disc quest) | all | loot |
| H55_ObeliskVisit / H55_ShantiriVisit (quests, ForcedObelisk/Shantiri) | RMG | battle, experience, skills |
| H55_SphinxVisit | RMG | experience, attributes |
| H55_MermaidVisit / H55_SummonTempleVisit | A2S1, RMG | dialogs, army |
| H55_HillFortVisit / H55_SpellShopVisit / H55_AstrologerVisit / H55_BlackMarketVisit / H55_SacrificialAltarVisit / H55_MemoryMentorVisit / H55_TradingPostVisit | MP, RMG, SP | stock window via the script visit (fixed client side) |
| H55_MagiHutVisit (Dimension Doors), H55_TavernVisit (Casino), H55_IllegalVisit / H55_WitchVisitDuel / H55_AbandonedMineVisitDuel (ARMG duel) | A1M9 with H55_DimensionDoorsOnThisMap = 1 (no shipped map sets it, the 5.5 RMG never places RMGDimensionDoor); RMG maps generated from 2P-Mini-Tu (tavern) and 2P-Duel-T | mana refill + town interface; bet won / lost, depleted; duel level once, 16 artifacts once, booster refused — T `HutOfMagiDimensionDoorInterfacesWithTheOwnTown`, `CasinoTavernBetsTheGold`, `DuelWitchHutGivesTheDuelLevelOnce`, `DuelAbandonedMineGivesTheDuelArtifactsOnce`, `DuelBoosterIsRefused` |

## 5. Script systems (H55-Core.lua, H55-Combat.lua)

| System | H5Reborn | Evidence |
|---|---|---|
| Detector threads, day/week/player polling (H55_ContinuesActivator) | OK | S, SCRIPTS §3 |
| Town Management ability: Town Gate / Conversion / Governance | OK (Governance appointment not exercised by bots: PART) | T TownManagement…, TownGate…, TownConversion…, TransformTown… |
| Mine Control guards / weekly refill | OK | S (refill = stock-matching truncation, SCRIPTS §5) |
| Mixed neutral stacks, NeutralStackSize, power rating | OK (start-up mix only via ForceMixedStacks: traced scheduler) | T NeutralStackSizeAndMixedStacks… |
| LowResGame, NoArtifactMerchantsInTowns, CompetitiveARMGTowns, BuildTowns | OK | T, S |
| Start army swap (H55_MakeStartArmy) | OK (2 maps exe-equivalent errors) | SCRIPTS §5 |
| Script-side skills (Wisdom extras, Insights, Secrets, Runelore, Necro leadership, Mentoring …) | OK: Wisdom, Insights, Secrets of Destruction, Bodybuilding + Statboost, Caster Certificate given and taken back; Necromancer leadership, Mentoring and the Runelore power are commented out in the 5.5 scripts (no effect exists) | T Mmh55Wisdom…, `InsightsAddsSpellPowerByLevel`, `LevelScaledScriptSkillIsGivenAndTakenBack` |
| Artifact sets (Legion, Dragonish, Sar-Issus, Moon Disc, Tomes, Guardian, Cornucopia, Necro, Pirate, Dwarven, Monk, Lion, Archer) | OK: set bonuses given and taken back, complete-set exchanges at Spell Shop / Memory Mentor / Astrologer / Black Market, Legion weekly recruits | T `DragonishSetGivesHalfAndFullSetBonuses`, `ArtifactSetBonusIsGivenAndTakenBack`, `BuildingExchangesACompleteSet`, `LegionAddsWeeklyRecruitsToTheHerosArmy` |
| Governors' bonuses | OK for the appointment bonuses (tested: Academy fort → Defence, altar → Knowledge 2, guild → Spell Power, all taken back on resigning); weekly growth: sweep only | T `GovernorGetsTheTownBonusesAndLosesThemOnResigning`, S |
| AICheatMode / auto teams (Nightmare/Savage) | PART: the cheat bonus itself is tested (§6); auto teams: path runs; on < 8-player maps H55_GameMode stays 0 like the exe | OPTIONS §4 |
| Duel mode (ARMG duel template) | OK: a map generated from 2P-Duel-T (MMH55-Templates.pak) is detected as a duel (H55_ARMG_Duel = 1) and huts / mines / boosters get the duel handlers | T `DuelTemplateMapIsDetectedAsADuel` |
| Prisons / potions / resurrection / mana regeneration | PART (sweep only) | S |
| H55-Combat first-turn free spells / summons / mines, caster mana | OK for casts (T ScriptCastsNeedNotBeTheCastersTurn), others PART | S combat scripts on battles with a human |
| Weekly reinforcements, resource payouts per player | OK | S |
| Campaign / scenario rules (conversion etc. off) | OK | OPTIONS §4 |

## 6. AI

| Feature | H5Reborn | Evidence |
|---|---|---|
| Stock adventure AI on MMH55 data (the user's exe) | OK | AI.md, map-sweep |
| Script AI natives (EnableHeroAI, attractors, flee, hiring filters) | OK | SCRIPTS §6 |
| `setvar ai_time_limit` | GAP (wall clock; not reproducible in lockstep) | SCRIPTS §3 |
| `setvar max_heroes_per_ai` (console) | OK: 0098de60 caps a computer player at it when 1..8 (hiring, prisons, SetPlayerHeroesCountNotForHire) | T `MaxHeroesPerAiCapsComputerPlayersOnly` |
| AI cheat bonuses via scripts | OK: a computer player's week adds the cheat gold to its payout and creatures to its built dwellings, a human's does not (the H55_GameMode gate itself: §5) | T `ComputerPlayersGetTheWeeklyCheatGoldAndCreatures` |
| Quantomas AI (MMH55.exe) | N/A | PLAN W9 |

## 7. Multiplayer

| Feature | H5Reborn | Evidence |
|---|---|---|
| Host runs the scripts, peers get state | OK | SCRIPTS §3 Determinism |
| Host's MMH55 settings used | OK | OPTIONS §2 |
| Script windows of script-made visits for the visiting player | OK (cause player sent with the event; fixed) | AdventureNetSession.BuildResult |
| Script questions answered by players in network games | OK — **fixed** (§3): routed to the players the script names, answered there | `ScriptDialogRouter`, T `ScriptDialogTests` |
| Combat scripts in network/hot-seat | N/A (stock: off; DLL option not offered) | SCRIPTS §1 |
| Tooltip overrides on peers | OK (in the synced game state) | §3 |
| PEST simultaneous turns | OK | SIMULTANEOUS.md |

## 8. Remaining gaps, by player impact
1. Script callbacks get no arguments: the exe runs every MessageBox / QuestionBox callback as "%s(%d,%d)" — name(X, n) / name(X, -1) — single player and network alike (CScriptConfirmCallback 0060d220, CScriptYesNoCallback 0060d4b0, CRunScriptCallbackCmd +0x1c / +0x20); X (CAdventureController +0x3c vf 0x2c) is not identified, so we run name() (SCRIPTS.md MessageBox row). Cut scenes / dialog scenes / map dialogs are still answered on the host.
2. Console: show_hero_mp and the UI-internal adventure commands; the "CHEATER" tag's readers (SCRIPTS.md).
3. OverrideObjectTooltipNameAndDescription "is not valid" (a destroyed but referenced object) is reported as "does not exist" (registry class not identified).
4. Governors' weekly growth, Town Management appointment by bots, prisons / potions / resurrection / mana regeneration and H55-Combat summons / mines: sweeps only.
5. Not reproducible in lockstep: `ai_time_limit`, AI-turn wall clock. Out of scope: DLL / QAI features (EE_* lobby options, MMH55Stats.xml groups, Quantomas AI). New spells / artifacts / classes beyond the stock tables: no faithful behaviour exists (PART by nature).
