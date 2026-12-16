# Interaction audit (mouse & keyboard outside combat)

Ground truth, in priority order:
1. **H5_Game.exe** (Ghidra 12.1.4, project copy `tools/ghidra-projects/input`, helpers in `tools/inputre`).
   Screen message observers: adventure `SFLB_AddObservers @0059a210`, town `SFLB_AddObservers @0061bcf0`,
   hero/town list `@005ec7e0`, hero screen `@006c6790`.
2. **Original UI data**: every button's commands per trigger, dumped with `h5tool ui-commands <xdb|prefix>`
   (click = `CommandsOnEnterState`, right = `CommandsOnRightClick`, dbl = `commandsOnLDblKlick`).
   Across all 78 stock `(WindowScreen)` files there are 262 distinct trigger/command pairs; **no** button
   has right-click commands and **no** button carries a hotkey (only `DefaultSubState`) — keys come from
   the input config, right-click behaviour from code.
3. **Key bindings**: `input_a2.cfg`, read at runtime by `game/src/Input/KeyBindings.cs` (which file: see
   *Key binding source* below, `src/H5.Core/IO/ProfileInputConfig.cs`) — sections `adventure_screen`, `town_screen`,
   `hero_screen`, `fort_screen`, `mage_guild_screen`, `tavern_screen`, `market_screen`, `town_build`,
   `buy_war_machine_screen`, `saveload`, `mpcreate`, global.
4. **Stock manual** (`Game Manual 3.0.pdf`): p.8 tooltips/right-click, p.10 creature info, p.17 hero
   management, p.20 town, p.46 control tables.

Status: **MATCH** (already right), **FIXED** (changed in this audit), **GAP** (not yet original).

## Key binding source
| Item | Original (evidence) | Ours | Status |
|---|---|---|---|
| Built-in defaults | None: the exe holds no bind table and the data paks hold no `.cfg`; bindings exist only by executing an `input_a2.cfg` from disk (00c12930 "Executing …"; a missing file executes nothing) | Same: no file → no bindings, logged `[H5] input: no input_a2.cfg …` | MATCH |
| New profile | 00834a30 creates the profile folder, then `CopyFileA(Profiles\default_profile\user_a2.cfg → profile)` and the same for input_a2.cfg (file names: globals 00fe6d04 / 00fe6d10, static init 00dc16c0 / 00dc16e0) | `ProfileManager.Create` / `Select` of a new name copy both from the install's `profiles/default_profile/` into `user://profiles/<name>/` (IndexedDB in the browser) | FIXED |
| Which file runs | Start-up 008352a0 (also 00835000): when `<profile>\user_a2.cfg` exists (004835e0, CreateFileA) 00834200 executes the profile's user_a2.cfg, `unbindall`, the profile's input_a2.cfg, `bind_update`, `..\profiles\p2pdir.cfg`; otherwise the same for default_profile (00834690) | `ProfileInputConfig.Resolve`: the profile's input_a2.cfg when its user_a2.cfg exists, else the install's default_profile copy | FIXED (was: install `profiles/<name>/`, then default_profile; our profiles are not in the install) |
| Profile switch | 00835530 (called from 0069c680 / 0069cd30 / 0069d390) → 00834a30 → 00834200 executes the new profile's files | `ProfileManager.Changed` → `KeyBindings.Reload` | FIXED |
| Profiles made before the copy | — (exe profiles always have it) | Port migration: a profile without the copies gets them on first load when the install's default_profile has them, so a browser that once saw the game folder keeps its keys on .pak-only visits | PORT NOTE |
| Browser, .pak files only, no earlier copy | — (the exe always has its install) | No bindings, as the exe without the file; the .pak picker also accepts `input_a2.cfg` / `user_a2.cfg` (placed as `profiles/default_profile/`) and says so (`web/game/H5Reborn.web/wwwroot/h5data.js`) | PORT NOTE |

Verified off-screen (stock install, fresh `user://` via APPDATA, A2M1): no profile → bindings from the install's
default_profile; an existing profile without the files → both copied, bindings from the profile copy; route plotted,
Space moved the hero. Test `ProfileInputConfigTests` (fallback, copy, copy used without the install, no overwrite,
no file, user_a2.cfg only). The web build was not rebuilt (shared code path; `h5data.js` passes `node --check`).

## Double-click timing
| Item | Original | Ours | Status |
|---|---|---|---|
| Threshold | No `GetDoubleClickTime` import; the exe reacts to window-message double clicks (`win_left_button_dblclk`), i.e. the Windows setting | Godot's Windows backend flags `DoubleClick` from the OS double-click messages | MATCH |

## Adventure map — mouse
| Interaction | Original (evidence) | Status |
|---|---|---|
| Double click own hero | Opens hero screen (manual p.17; dblclk handler @00597640 → @00594e60) | FIXED (also selects it) |
| Click own hero, none selected | Select + focus | MATCH |
| Click another own hero while one is selected | Destination: approach & open exchange (manual p.46 "Click on friendly hero"; MeetHeroes cursor) | FIXED (was: select) |
| Click selected hero | Nothing | MATCH |
| Double click own town | Town screen (manual p.20) | MATCH |
| Single click own town, no hero selected | Focus only (was: opened the town) | FIXED |
| Click location/object | Set destination, route shown; click again or double click → move (manual p.46) | MATCH |
| Aimed adventure spell | Next click is the target; Esc cancels | FIXED (Esc) |
| Hover object → tooltip | TooltipContext AppearDelay 300 ms, full window after 2000 ms; windows ADV_OBJ_TOOLTIP / MONSTER_TOOLTIP (UIGameRoot) | FIXED (new `AdvTooltip`: stock background + text templates; monsters use `roughAmounts.xdb` Few…Legion and courage texts) |
| Right click object | Full description window (manual p.8) | FIXED (shows the full tooltip at once; right-drag still rotates the camera) |
| Tooltip layout details | Hero face, army as creature icons with counts (CreatureFace slots), Attributes rows, threat level (`ARMY_DANGER_*`, enum @00ad3e50) — windows built from their UI data (layout 005f87c0 / 005f6680 / 005f78c0, army faces 005f8050, attribute rows 005f7d90 / 005f63c0, monster 005fc420); see AUDIT_UI *Adventure object tooltip windows* | FIXED (hero, town, monster and common-object windows: `AdvTooltip.ObjectContent` fills the same ArmyWnd faces through `FillArmy` with the record's exact / rough detail and the threat level; the MoreIcon per 005f61d0) |
| Wheel / right-drag / middle-drag / Ctrl+drag | Camera zoom/rotate/strafe (input_a2.cfg `+camera_*_mouse`) | MATCH (AdvCamera) |

## Adventure map — keyboard (`adventure_screen`)
| Key | Action | Status |
|---|---|---|
| Space | MB_Move_Hero (00599bd0): wakes the selected hero if it sleeps (hero list 0x5f0 vf 0x3c / vf 0x38(hero, 0)), then 006049d0 moves it along its stored route (hero vf 0x1c) — the route stays with the hero after a move that ends short and is shown again when the hero is selected / its turn starts | FIXED (the route was dropped after each move, so Space did nothing on later turns; the wake was missing) / FIXED (the route is the hero's stored tile path as in the exe: plotting is the world command CSetWalkPathCmd (vtable 00e0d730, execute 004308f0: path search 00ceb710 / 00cebd50, then IAdvMapMovable vf 0x18 = 008dd910 stores it at object +0xd4), saved by the CAdvMapMovable serializer 008e6190 as chunk 9; ours `SetWalkPathCmd` → `HeroState.WalkPath`, saved with the game and replayed over the network; was: a per-screen destination, re-pathed, not saved) / UNVERIFIED (the exe consumes the path by index (008e4340); ours trims it to the hero's tile after a move along it and drops it when the hero moves elsewhere) |
| N, Tab | MB_Next_Hero (skips sleeping heroes) | FIXED (sleep) |
| 1–8 / Ctrl+1–8 | select hero / town | MATCH |
| Enter, NumEnter, E | JogDialButton (end turn) | MATCH |
| Esc, F10 | input_esc_menu — clears aimed spell / route first (manual p.46) | FIXED |
| F4 | input_game_options | FIXED |
| C | SpellBookWindow | FIXED |
| A / I / S / V / H | hero screen pages (Army, Inventory, Skills, Abilities, Biography) | FIXED |
| O, Q / L | objectives / objectives log: L = 0058c790 → mission box tab 1 (FUN_00603a90(…, 1, …)); "information" 0058c710 tab 0, K 0058c810 tab 2; input_adv_show_objectives (O/Q) has no adventure observer — the HUD button `OnJog-Scenario` (UI/AdventureScreen-heavy) carries a GameMessageReaction on input_adv_show_objectives running `Scenario.(UISDirectRunReaction)` → ARSendGameMessage "information", i.e. 0058c710 (tab 0); in the mission box itself (005bb180) O/Q/L/K run 005b1c00 → 0067b010 | FIXED (L opened the objectives tab, now the log) / MATCH (O/Q → "information" → objectives tab, verified from the HUD data) |
| T | adv_show_town (the interface's selected town — record +4, 00603880 — opened by @00604990 → 006047f0; townG, was: the town of the selected hero; @0058c320: not in ghost mode — 00603560 = local player vf 0x44 == 2 — nor while +0x77d is set or 00603980 blocks) **and** flip_floor (0059a3a2 → 00597c10; both bound in the file) | FIXED (uiC): one key event carries every command it fired (00494370 walks the command hash map 00fd2dc0 and collects them) and the screen walks its observer table in the order the observers were added (0059e770 over the vector filled by SFLB_AddObservers 0059a210 through 0059f560 → 00492600 → 00492660 = append), stopping at the first observer whose command fired (00493300) and whose handler returns 1. flip_floor is added at 0059a3a2 (00597c10 always returns 1), adv_show_town later at 0059ae70 (0058c320, also always 1): a key bound to both — T in the stock file — only flips the floor, adv_show_town never runs from it. `HandleAdvInput` drops adv_show_town when flip_floor fired (was: both dispatched; adv_show_town still skipped in ghost mode when bound alone) |
| U | flip_floor | MATCH |
| M | show_heroes_mana (toggle mana bars in the hero list, @0058deb0) | FIXED |
| Z | sleep_wake_hero (@0058c3a0: not in ghost mode, 00603980 clear; hero list +0x5f0 vf 0x3c = 005eb460 tests, vf 0x38 = 005ec920 adds / removes the hero id in the list's vector +0x114..+0x118) | FIXED (Zzz marker on the hero list, Next Hero skips) / MATCH (not saved: the set belongs to the adventure screen's hero list object (005ee6d0, vtable 00e28224); the only code touching +0x114 / +0x118 is its constructor 005edaf0, destructor 005efd00, refresh 005ec980 (HeroSleeping) and these two slots — no serializer, so a loaded game starts with every hero awake, as ours) |
| G | adv_dig → 005a4860 (observer 0059aae0): DIG_CONFIRMATION box, then the dig command (AUDIT_ADVENTURE "Dig checks") | FIXED (implemented with the Tear of Asha rules; row was stale) |
| K | input_adv_show_kingdom_overview → 0058c810 (observer 0059ad40): as 0058c710 but also refused in ghost mode (005b21d0 on the local player +0x3c: vf 0x44 ≠ 2), mission box tab 2 | FIXED (screen built earlier, see AUDIT_UI "Kingdom overview"; now skipped in ghost mode) |
| P | input_open_puzzle_map → 0058c8a0 (observer 0059b1b4): only when the screen state +0x44 is 0 (00603360) and the world has a puzzle map (world vf 0x108 = 0098cf90 → +0x124, which 009960e0 = world vf 0x10c sets only when the map holds a Tear of Asha); then 0076d460 / 00838c10 open CPuzzleMap | FIXED (P opened an empty puzzle on maps without a Tear of Asha; screen built earlier, AUDIT_ADVENTURE "Puzzle map screen") |
| F5–F8 | quicksave/save/load/quickload | MATCH (Save.SaveHotkeys) |
| Home, Insert/Delete, arrows, PgUp/PgDn | camera | MATCH (AdvCamera) |
| Backspace, Ctrl+Enter, Ctrl+A/T/R | chat (network only): enter_chat opens the edit line unless it is open (0074b0f0), chat_to_all / team / race pick the destination and open it (0074af10 / 0074afb0 / 0074b050); Enter sends and closes (0074ac90), Esc / focus loss cancels (0074ad70 / 0074adf0), a typed "/a ", "/t ", "/r ", "/name " changes the destination (0074a760); toggle, activator, panels per 0074a2b0 / 0074a4b0, the block placed by the toggle place (0074ab60), lines fade after 300 s over 60 s, at most 0x30 (0074b5d0) | FIXED (`MapChat`, network games; dev `--adventure-chat-test`). FIXED (townF: ui_open_chat_in_game — 0074e200 registers it with 1.0 at level 2 (00c11400; the three chat durations at level 0), the level of the variables the profile file user_a2.cfg keeps (the stock default_profile has `setvar ui_open_chat_in_game = 1`, no duration); the toggle 0074a960 writes it, the window starts from it (0074c0e0 at 0074d41a, 0074b520): `MapChat` reads it and stores it in the profile (`OptionsStore.Store`); was: always open, not stored). FIXED (townG: clicking a name in a line — 0074bc00 gives a line with a sender a clone of the output panel's PlayerBtn template (Player.(WindowMSButton).xdb) at the item's position, named PlayerBtn%d; its state reaction sends chat_player_selected, which 0074b8f0 passes to 0074b540: the line whose button has that name → 0074b150 takes the kind-4 destination with the line's sender id as the one-off destination (+0xec, as a typed "/name ") and opens the edit line (+0x3d, as chat_input_activate 0074ac40); none for the local player's own lines; `MapChat.PlayerSelected`, screenshots both sets with `--adventure-chat-test` (a line from "Rival", click: "To Rival:")). The button's size: MATCH (uiG: 0074bc00 gives the clone only its position (the item's, vf 0xc) and its name; the vf 0xfc call that follows is on the line item, not the button — the item's alpha, as the announcement box's 00667420 — so the template's 16 × 16 stays). FIXED (uiH: the combat screen's chat line — the combat screen's ctor 0054c2f0 always makes the same chat object (0074d620 → 0074c0e0 with the screen's +0x43c session, kept at +0x440), enables it only with a live session (vf 0x38(+0x43c set)) and places it once with vf 0x24(3) = 0074ab60 at the third toggle place, ChatToggleCombatPlace (the places 0074c0e0 fetches in order: Adventure, AdventureNoMinimap, Combat, CombatNoATBBar); no code calls vf 0x24(4), so ChatToggleCombatNoATBBarPlace is never used; the keys are in input_a2.cfg's combat fight and tactic sections (enter_chat, chat_to_all / team / race, as the adventure's). was: none, `MapChat` was built only by the adventure screen, which a network battle parks. Now `NetBattleLauncher` adds `MapChat.ForCombat` (place ChatToggleCombatPlace, keys from the combat_screen section read by the chat itself; the combat screen's own keys take no Ctrl chord or Backspace) once the screen is built; dev `--advnet-battle` has the guest say a line. Shots uiH net/join_02_battle (stock), netm/join_02_battle (MMH55). MATCH (uiI: the combat chat does not share the adventure chat's lines — 0074d620 allocates a new 0x134-byte chat (ctor 0074ba20 zeroes its line store) for each combat screen, and each chat's update 0074b5d0 drains the session's queue (+0x1c vf 0x1c / vf 0x24) into its own lines, so a line said during the battle lands only in the combat chat and the adventure chat keeps its earlier lines; ours: `MapChat.ForCombat` is a new object polling the same replica queue while the adventure screen is parked). FIXED (uiI: the fourth place window is named ChatToggleCombatNoATBBarPlace (ChatToggleCombatNoATBBar.(WindowSimple).xdb); ours hid it by the file's name, so it stayed shown — harmless, its shared part has no background, unlike the other three places (the toggle's arrow); the second arrow over the stock creature portrait in uiI net/join_02_battle is the combat HUD's own ATB toggle (UI/CombatArena-FPP-2/OnJog-AtbToggle, the common ButtonMinimizeMaximize art), not the chat). The line's first letter: MATCH (uiI: the line is the panel's ChatItemTemplateView at x 0 of ChatOutputPanel (x 16), not clipped (AUDIT_UI "Child window clipping"); the italic 'r' of "rghth" is drawn whole, enlarged in uiI c4.png). GAP: the space after a command and the output panel growing with the place are read from 0074a8c0 / 0074ab60 without a run of the original |
| Ctrl+Shift+T, Ctrl+D | editor cheats in the shipped file | disabled (retail) |
| Shift+Tab, Ctrl+E (manual only) | not bound in the 3.1 input file | not implemented (input file wins) |

## Hero / town list (TownHeroPanel)
| Interaction | Original | Status |
|---|---|---|
| Click portrait / town icon | hero_click / town_click → select & focus | MATCH |
| Double click portrait | hero_dbl_click → hero screen (manual p.17) | FIXED (was unhandled) |
| Double click town icon | town_dbl_click → town screen | FIXED (was unhandled) |

## Town screen
| Interaction | Original | Status |
|---|---|---|
| Click building | Nothing — `click_pointer` handler @00613130 returns 0; hover highlights | FIXED (was: opened it) |
| Double click building | Opens it — `dblclick_pointer` @00619a30 → @00616bf0 (manual p.20) | FIXED |
| Click visiting/garrison hero portrait | Nothing (click_pointer) | FIXED (was: opened hero screen on any top-row slot click) |
| Double click hero portrait | Hero screen (@00619a30 → @00619320; manual p.10 "heroes exchange screen … double-clicking") | FIXED |
| Double click a stack | Creature info (manual p.10) | FIXED (`CreatureInfoWindow`, stock UI/CreatureInfo) |
| Drag / Shift-drag stacks | town drop 00615670 (hero screen 006c5e60, garrison 00652b70, meeting 00649e70): Shift (the screen's "shift" flag, 00492a40) → split window 00587bd0 / 00587cf0; same creature → merge 0061f970 (inside one army too); else move / exchange 0061f8b0 | FIXED (stacks of one creature inside an army were exchanged, not merged; the split window was a "number to move" box without the controller's rules — see AUDIT_TOWN "Split window"; garrison / caravan screens had no split) / FIXED (uiD: the generic dragger's states — no drag threshold, a click picks the stack up and the next release drops it, a double click on the hanging stack opens the info and puts it back; AUDIT_UI "Drag start / visuals") |
| Keys B R G T M Q X Y Z F, N/P, U, Space, A/I/S/V/H, Esc/Enter/E | town_screen section | FIXED (were missing) — Space: the town hero command 004f58e0 also swaps two heroes (AUDIT_TOWN "Garrison ↔ visiting") |
| Right click building | Building tooltip while held (UIGameRoot ID_TOWN_HALL_TOOLTIP = Tooltips/TownHall/BuildingToolTip, nameDesc.txt). 0061a5d0 builds the 0x48 tooltip object (00585d40 → 00585cb0: three strings + a map) with name, description, an empty third text (DAT_00e49148 = "") and an empty cost / prerequisite map (bucket count 00cef2a0(10), nothing inserted) | FIXED (name + description) / MATCH (no cost or prerequisite rows in the exe either: those are filled only by the town hall's build tooltip). Placement FIXED (uiC): the screen's tooltip source (+0x4cc, 0061b690) hands the manager the record of 0061a5d0, whose anchor (+0x14..+0x24) is 006b9c10 = the building model's geometry points (006b9960 ← 00468900 by the model's id) through the scene camera and 006b9390 (screen box, clamped and shrunk as for a combat unit); `TownScreen.BuildingAnchor` projects the shown model's mesh vertices and places by `UiTooltipPlacement.Place` (above, else left, else right; was: beside the cursor). Captures uiC/shots/ttipP3_{stock,mmh}.png. GAP: which point lists 00467f50 collects (all mesh vertices assumed; animated poses not followed) |
| Sub-screens (fort, guild, tavern, market, blacksmith, hall) | Close with their section keys / Esc (jd_button_0); right click does **not** close | FIXED (right click used to close them) |

## Hero screen
| Interaction | Original | Status |
|---|---|---|
| Esc | close_window | MATCH |
| Right click | Description (never closes) | FIXED (right click used to close the screen) |
| A / I / V / H | page keys (hero_screen) | FIXED |
| W / S | input_hero_page_up / _down (006c3160 / 006c31c0): page p (1..5) ± 1, then (n + 4) % 5 + 1 → 006c1f70(page, 1), wrapping. Mode +0x7dc = 6 is the Memory Mentor's unlearn mode (set up by 006c2da0: page 4 and every bookmark but `Skills` / `Abilities` hidden, vfunc 0x44(0)); there n ≥ 5 → 3 and n < 3 → 4, so both keys toggle Skills ↔ Abilities. 006c1f70 in that mode accepts only pages 3 / 4, a change of page clears the picked skill (+0x7e4 = 0) and never closes; A / I / H (006c2ec0 / 006c2f50 / 006c30d0) do nothing there | FIXED (were unhandled; then the mentor mode let every page, key-closing and bookmark through and kept the pick across pages). Off-screen A2M1 stock + MMH55 (`--input-test=…mentor…`): only the Skills / Abilities bookmarks shown (MMH55 data hides its Skills bookmark, so one), W / S toggle, A / I / H ignored |
| A / I / V / H on the page shown | 006c2ec0 / 006c2f50 / 006c30c0 / 006c30d0 → 006c1f70(page, 1): the key of the page already shown closes the screen (close_screen 006d0960) | FIXED (only switched pages) |
| F | hero_unlearn_skill (006c1dc0): only in mode 6 (unlearn) → 006c11a0 → 006c0fb0, the UnlearnSkillOrPerk question of the jog dial button 2 | FIXED (F asks to unlearn the picked skill / perk at the Memory Mentor; elsewhere ignored) |
| Double click a stack | Creature info | FIXED |
| Artifact slot double click (`slot_dbl_click`) | 006c6790: worn → bag row 0 column 0 (code 0x400); carried → first empty paper-doll position of its type, else the first of its type (hero vf 0xa0 = 00b4d1c0), via 006be3f0 + CSwapMoveArtifactCmd; the met hero of another player → DENY_ROB_ALLY_HERO; off in modes 3/5/6 (006c0600). `slot_click` does nothing. Details in AUDIT_UI.md "Hero screen artifacts" | FIXED |

## Dialogs and lists
| Item | Original | Status |
|---|---|---|
| Message / question boxes | Enter = OK, Esc = cancel | MATCH (AdvDialogs) |
| Game options, Esc menu, Save/Load, Custom game, Hall of fame | Esc closes (global close_window / saveload / mpcreate), Enter saves/loads in Save/Load | FIXED (`UiScreen.Input.cs`; options and Esc menu ignored Esc) / FIXED (Esc still did nothing in Game options, Save/Load, Custom game and Hall of fame: Godot turns the screens' node names "X.(WindowScreen)" into "X_(WindowScreen)", so the table never matched; found by the UI sweep) |
| Creature info | Any click / Esc / Enter closes | MATCH |
| Map list, save list, lobby lists | Double click accepts | MATCH |
| Campaign briefing bonus | Double click = select bonus and start (`select_bonus_and_start`) | FIXED (was unhandled) |
| Tavern face | Double click hires | MATCH |
| Main menu keyboard | No input_a2.cfg section | MATCH (none) |

## Shared UI runtime fixes (reported by other workstreams)
| Item | Original (evidence) | Status |
|---|---|---|
| Markup inside inserted values | Stock templates insert formatted strings (BuildingToolTip nameDesc.txt inserts descriptions containing `<color_default>`/`<br>`; owned.txt inserts a colour-tagged name); the original renders them formatted | FIXED (`UiMarkup` parses `<value=…>` contents in place; test `MarkupValueTests`) |
| Player colour names | UI/RefTables/PlayerColourSchemes.xdb: PCOLOR_BLUE → dark_blue*.txt ("Blue"), PCOLOR_TEAL → blue*.txt ("Teal") — the text files are cross-named | FIXED (`AdvColors.TextName` reads the table; the hot-seat code's compensating swap removed) |

## Verification
Off-screen runs with `--input-test` (`game/src/Input/InputTestDriver.cs`) on A2M1 at 1920×1080:
double click town → town screen; single click on City Hall → nothing, double click → hall; Esc → hall
closes, Esc → town closes; double click hero portrait → hero screen, I → inventory, right click keeps it
open, Esc closes; F4 → options; Z/M; route plotted then cleared by Esc; tooltips for a monster
("Steel Golem / Horde / Courage: Unpredictable") and a hero (name, level, owner, army).
Screenshots: `%TEMP%/claude/…/scratchpad/inp/shots/`.
