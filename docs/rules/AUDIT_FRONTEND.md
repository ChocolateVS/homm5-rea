# Front-end audit (main menu, credits)

Ground truth: stock data (`UI/MainMenu2`, `UI/Credits`, `Arenas/Interface/*`) and H5_Game.exe
(headless Ghidra, private project `tools/ghidra-projects/frontend`, helper `tools/frontend/ghidra.sh`).
Status: **MATCH** (already identical), **FIXED** (changed to match), **GAP** (not yet done).

## Main menu 3D backdrop (`NUI::CMainMenuScreen`)

| Item | Original (evidence) | Ours | Status |
|---|---|---|---|
| Scene | `Arenas/Interface/MainMenu/MainMenu.(ArenaDesc).xdb`, static resource 0x00fddb48 initialised at 00db2da0; loaded into a 3D window by 00694610 | `game/src/Arena/MainMenuBackground.cs` | MATCH |
| Is it a video? | No: a live 3D scene. `movies` (UIGameRoot) only lists the intro logos; no menu movie is referenced | live scene | MATCH |
| Camera | `cameraFlyupRole` = animated `_(Model)/Cutscenes/camera` + `Mainmenu_H5A2_Camera` (idle00, 30 s, seamless loop). 00694490 → 007d1b80 builds the animated model and wraps it in a track-camera operator 007d2140, which reads the world matrix of the bone named `camera` each frame (007d20e0). Engine camera forward = local +Y, up = +Z | Godot camera = bone global transform (local +Y→−Z, +Z→+Y after the basis change) | FIXED (was static `initialCamPos`, mis-read) |
| Projection | FOV/near/far from `initialCamPos` (54.43°, 0.5, 10000) passed to the operator (vtable +0x3c / +0x40); projection 00cf7c30: FOV horizontal while H/W ≤ 0.75 | `FrontEnd/ExeProjection.cs`; 4:3–16:9 exact, wider than 16:9 keeps 16:9 vertical extent (Hor+, user-requested extension) | FIXED |
| Animated troops | every ArenaEnvObject with an AnimSet loops its idle00 (Cyclops, Haven troops, griffin…) | `CharacterBuilder.BuildFromModel` per object | FIXED (were static meshes) |
| Effects | 13 ArenaDesc effects (leaves, glow, mist wall, arrows, fire wall, meteors, dust/blood, clouds, earthquake, storm…), empty Locator = scene origin | `EffectPlayer.Play` at origin | FIXED (were missing) |
| Scene clock pre-roll | 00694610 updates the scene to 10000 then 10001 ms before the camera operator starts at that time | effects and idles sought to 10 s; camera clip starts at 0 | FIXED |
| Placement matrices | written with Y negated relative to mesh/skeleton space (only the Background card matters: lands far behind the walls) | conjugated by diag(1,−1,1) | MATCH (kept, now documented) |
| Uncovered sky | the 3D window clears to the scene colour | backdrop viewport opaque, background = AmbientLight FogColor | FIXED (was black) |
| Ultrawide | n/a in original (3.1 crops by fixed horizontal FOV) | Hor+ beyond 16:9, scene fills the sides | FIXED (extension) |
| Menu music | `MAIN_MENU_MUSIC_ID` (006931a0), `MP_MAIN_MENU_MUSIC_ID` in multiplayer pages | — | GAP (audio workstream) |
| Ambient lighting / materials | AmbientLight `Rampart_Sky` | approximate (sun + ambient) | GAP (rendering workstream) |

## Main menu pages (`UI/MainMenu2`)

| Item | Original (evidence) | Ours | Status |
|---|---|---|---|
| Page switching | panels toggled by UISRunReaction / ARSendGameMessage commands; the data has **no** slide/fade animation commands | `ShowOnly` show/hide | MATCH |
| Buttons | single, multi, options, high_score (hall_of_fame), credits, main_menu_exit (string table at 006939a0) | all wired | MATCH (credits FIXED) |
| Version text | literal L"3.1" (00693370) into `Version` | "3.1" | MATCH |
| Credits | `credits` → CCreateCreditsScreenCmd → CCreditsScreen | `FrontEnd/CreditsScreen.cs` | FIXED (was unhandled) |
| User campaigns | Single Player → User Campaign (`UI/MainMenu2/SinglePlayer/UserCampaign`, reaction `user_campaign`): 0069f89a → submenu state 0xb, the SelectCampaign submenu in mode 1 (+0x4c): list 0076f3f0 (the Campaign resources under `UserCampaigns`, 009d2ad0), panel `MenuPanel%02d` with count + 1 (00699dc0: MenuPanel01 = Back + Load Campaign, MenuPanelNN = NN − 1 CampaignBlocks), blocks filled as the standard list (0069a600 → 0069a290); the completion box uses T_CAMPAIGN_COMPLETE_* in mode 1 (0069a920). Load Campaign (`LoadCampaignBtn`, `select_load_user_campaign`) → 0069a120 → 00699cc0 → 007f9480 type 6 (007ffa10; ID_LOADCAMPAIGNSCREEN 007f9bb0, UI/SaveLoad/CampaignSpecific) | `CampaignMenu`: `user_campaign` shows the user list (`CampaignFlow.UserCampaigns`, `MenuPanel{count+1}`), missions / PWL as for the standard set (`CampaignFlow.Find` searches both lists); after a user campaign's mission the menu returns to the user list; capture screens3/out/user_campaigns.png (no user campaigns installed: MenuPanel01) | FIXED (was unhandled) / GAP: Load Campaign (type-6 load screen 007ffa10) not built — traced further: the button's UISRunReaction sends `select_load_user_campaign` (0069a120) → 00699cc0 → 007f9480(type 6) → `CCreateSaveLoadMenu<CLoadScreen<SCampaignHeaderInfo>>` (vtable 00e466a8, 007ffa10, header text `load_campaign_header`, window UI/LoadCampaign: SaveInfo, LoadsList, CampaignSpecific Load / Delete / Header / SecondBackground, Cancel); the screen (`CLoadScreen<SCampaignHeaderInfo>`, RTTI 00f411f4, vtable 00e46dbc) differs from the other load screens in slot 0x40 = 00805c10 (Load: the selected entry 007fa490; 00805d50 checks the world's map description, else `save_wrong`; without +0x298 the `load_shure` box; then vf 0(2)) and slot 0x4c = 00805500 (007fd9c0(1): selection → 007fd0b0 + the campaign definition 007f7bb0, missionscount / campaigndescription); the entries are *.sav files read by one of the per-header enumerators 007eae10 / 007ef810 / 007f30d0 / 007f3390 / 007f2e10 / 007e5370 / 007e5580 (each lists `*.sav` of a folder and keeps the files whose header reads as its type) — which one and which folder (CustomCampaign.sav, 00fe2950, is the user-campaign progress file) is not identified, so the list's content is unknown; more than 9 user campaigns (no MenuPanel11) not traced |
| Replays / movie maker | panel `LoadReplay` (Back / ReplayCombatBtn / LoadDialogBtn / MovieMakerBtn), handler 006922b0 (00694310 adds ID_LOAD_COMBAT_MENU_PANEL when the window has no LoadReplay): `load_replay_back` → submenu state 3; `replay_combat` → 00692150 (setvar start_combat_replay_movie_maker 0, then the load list 00691f10 → 007f9480 type 1 = 007ffb50); `start_movie_maker` → 00692200 (the same with 1.0); `replay_dialog` → 00691fa0 (007f9480 load list); the combat replay screen (UI/CombatReplayScreen, jog dial; messages 007ae030: load_replay, play_pause, rewind_*, step_to_*, camera*, speed_*) | no button of the 3.1 menus leads to LoadReplay (the opener of state 3's panel is not traced); not built | GAP (needs a combat replay recorder / player; the menu's replays are combat replays — how the exe records them, and whether anything adventure-side with the real-time script clock (docs/mmh55/SCRIPTS.md §3) is involved, is not traced: do not assume command replay suffices) |
| Triple duel (3×3) | Hot Seat → Triple Duel ("Chess 3x3", `triple_duel_mode_hotseat`): 006918d0 → 00730e50(1) → `CHSDMWaitScreen<CTripleHeroesView>` (ctor 00734310, set-up 00733290); network: `CMPDMWaitScreen<CTripleHeroesView>` with `CDMMultiplayerHost/ClientLogic<…>`, `CSetPresets` / `CStartDMGame<CTripleHeroesView::SState>` | hot seat built: `Combat.TripleHotseatDuelScreen` (picks), H5.Combat `TripleDuel.cs` (battle), `Combat.TripleRotator` (in-battle switcher); details in the section "Triple duel" below | FIXED (hot seat; was unhandled) / GAP: network triple duel (see below) |
| Hover/click sounds | button sound refs in the window xdbs | — | GAP (audio workstream) |

## Credits screen (`NUI::CCreditsScreen`, 00793d20 / 007942a0 / 007936b0 / 00794970)

| Item | Original (evidence) | Ours | Status |
|---|---|---|---|
| Backdrop | its own 3D view of `Arenas/Interface/Magic_Guild` (resource 0x00fe34d8, initialised at 00dbbf20), object `mgi` set to upgrade 5 (vtable +0x10 with 5), 10 s pre-roll | `Town.TownScene3D` + `ShowLevel("mgi", 5)`, effects sought 10 s, exe projection | FIXED |
| Window | `UI/Credits/CreditsScreen` (TextPanel 347×698 at right edge −57, margins 50; TextItem template hidden) | stock window via `UiScreen` | FIXED |
| Text | T_CREDITS (Credits.txt) then T_NIVAL_CREDITS (Nival.txt), split at "\n", one TextItem per line, mlTags `credits_h1/h2/body` | same | FIXED |
| Scrolling | lines created at the panel bottom while the last line's bottom ≤ panel height; move up by `credits_move_speed` px/s (code default 30, stock autoexec 40); destroyed when y + h < −1 | same | FIXED |
| Fast mode | ×300 while flag +0x1c0 set until the Ubisoft block ends; the constructor clears it (normal path never fast) | not used | MATCH |
| Fade | `credits_fade_zone` (default 1/6): alpha 1 while d < 1 − 2z, ramps to 0 over 2z (007936b0) | `CreditsScreen.Alpha` | FIXED |
| End of roll | no auto-close or loop; stays on the backdrop | same | MATCH |
| Close | `esc_pressed` → `close` (UI/Credits) | Esc → main menu | FIXED |
| Music | `CREDITS_SCREEN_MUSIC_ID` → `Sounds/_(Music)/Credits/Final-Credits` (fade 2000 ms) | — | GAP (audio workstream) |

## Triple duel ("Chess 3x3": `CTripleHeroesView`, `CDuelArmyStorage`, `CTripleHeroesRotator`)

Traced with a private Ghidra copy (scratch `triple/`). Tests: `tests/H5.Combat.Tests/TripleDuelTests.cs`. Captures:
`triple/out/t1` (pick screen), `t2` (battle start, both switchers), `t3` (side 0 switched to its second army: placement),
`t4` (after accept + start: combat goes on with the new army).

| Item | Original (evidence) | Ours | Status |
|---|---|---|---|
| Pick screen | UI/MPDMWait as the duel; 00747cc0 per page: view tripleView_host (page 0) / tripleView_client (page 1), its highlight, host_info / client_info hidden (vf 0x44(0)), one icon `triple_hero_%d` per slot | `TripleHotseatDuelScreen`: both views shown, the current page's highlight, arena / buttons / Next-Back pages as the duel screen | FIXED |
| Page state | `CTripleHeroesView::SState`: 3 slots of 0xe8 bytes (+0 set, +1 random, +0xe4 preset); 00748510 rejects a state without exactly 3 | three slots per page | FIXED |
| Slot choice | drag and drop: drop test 00747300 (from a slot: the slot is set; from the grid: the random cell or a preset no fixed slot of the page holds); drop 00748290..007483ed: grid → slot fixes the preset (random cell: random), slot → slot swaps, slot → off the slots makes it random | the same with a press on a grid cell / slot and a release on a slot (`--triple=a,b,c` dev hook fixes page 0) | FIXED |
| Random slots | 00748050 after every change and at the page build (007483f0): the pool = presets no fixed slot of the page holds; each slot not fixed takes FUN_00b25910() % pool and removes it; an empty pool clears the slot (00747660) — so a page never repeats a preset and starts with three random slots | same (Godot's generator for FUN_00b25910, as the duel's random cell); random slots show the view's related texture `random` | FIXED |
| Grid click | the click pick of the duel screen (00730ba0) is the CHeroInfoView instantiation; the triple one not traced | a click alone changes nothing | GAP |
| Battle set-up | CDuelCombatCmd 00a77b10: pairs (A[i], B[i]) for i < min(lengths), per pair the random hero set-up 00a77610; loader 008560a0 loads each pair into the two armies (00853e70) and adds them to the side's CDuelArmyStorage (army vf 0xc4 = +0x60; storage vf 0 = 00863c50 → CDuelArmy 008639b0, capturing the army); then storage vf 0x10(−1) and vf 0x10(0) | `TripleDuelSetup.Create`: pair 0 as a duel, armies 1–2 stored with their heroes and unplaced units; heroes per pair by `Adventure.DuelHeroes(seed + i)` | FIXED / UNVERIFIED: the RNG order of the exe's per-pair loads and hero rolls |
| Which army is alive | CDuelArmy vf 0 (00862ef0): unplaced records (+0x34 ≠ +0x38), or a creature unit that is not vf 0x5c / vf 0x58 | `DuelArmyAlive` | FIXED |
| Defeat / victory | army vf 0xe8 (004d8b00): with < 2 duel armies the army test (vf 0xe4), else vf 0xe4 and no alive duel army (storage vf 0x1c); used by the end check 00af4f40 | `CheckEnd` via `SideDefeated` in a triple duel | FIXED |
| Forced switch | combat step 00af5930 → 00af23f0 (after the end check, before a turn is given): unless any army places (vf 0xb8), attacker then defender: current army defeated and storage vf 0x40 → CSetCurDuelArmy(current index) | `TripleForcedSwitch` in `AdvanceUntilDecision` | FIXED |
| May switch | storage vf 0x40 (00862de0): pending → yes; side defeated → no; outside its placement no while any army places; current army defeated (and the battle goes on) → yes; else outside its placement: not switched by choice (+0x1c) and the actor whose turn it is belongs to the side | `CanSwitchDuelArmy` | FIXED |
| Choose (CSetCurDuelArmy 00a77300) | current army standing and nothing pending → switched-by-choice flag (vf 0x30(1)); a living current army without a pending choice leaves (vf 0xc(0)); from the index the first living army (wrap) becomes current (vf 0x10); pending (vf 0x34) | `SetDuelArmyCmd` → `SetDuelArmy` | FIXED |
| Accept (CAcceptCurDuelArmy 00a774d0) | needs pending; both sides switched by choice → the opponent's flag is cleared; pending off, accepted on (vf 0x38) | `AcceptDuelArmyCmd` | FIXED |
| Leaving army | capture 00863640 + 008637f0: war machines and living creatures (not vf 0x5c; vf 0x58 only with vf 0x70) go with the army, the dead stay; the hero leaves (army vf 0x48(0)) | `Withdraw` (living = Count &gt; 0 and not Removed; vf 0x70 not identified: removed stacks stay) | FIXED / UNVERIFIED: vf 0x58 / 0x70 |
| Returning army | deploy 008631f0: hero back (vf 0x48), units back (vf 0x4c) at their cells; a taken cell → nearest free cell (army vf 0xc8 = 004d9a00 → FUN_00b5f9f0) | `Deploy`, the engine's `NearestFree` | FIXED / UNVERIFIED: FUN_00b5f9f0's search order |
| New army | never-placed records → army vf 0xd4 (004d9520): deploy columns for both sides (004d8c10), auto placement (vf 0x44 → FUN_0085a190), the side places like the tactics phase (+100 flag); its end (vf 0xd0 = 004d9400) places both armies (vf 0x128 = 004dc0d0), whose capture with the accepted flag (storage vf 0x28 = 00863980 → 00863640) gives every unit ATB = battle RNG vf 8(0, 1.0) | mid-battle tactics (`MidBattleTactics`), `EndMidBattleTactics` (random ATB when accepted) | FIXED |
| ATB of a returning army | the accepted capture runs from 004dc0d0, which is reached after a placement; whether a re-deployed (placed) army gets it is not traced | units keep their ATB | GAP |
| New hero's ATB | not traced | 0 | GAP |
| AI side's accept | the combat's timed state 00af4ad0 (state 1 → CAcceptCurDuelArmy on +0x2c's storage) not traced | an AI side's choice is accepted at once | GAP |
| AI switching by choice | no AI caller of CSetCurDuelArmy found besides 00af23f0 | the AI never switches by choice | UNVERIFIED |
| In-battle switcher | CTripleHeroesRotator (0057f290 / 0057e8b0, windows TRIPLE_ROTATOR_LEFT / _RIGHT): icons icon_0..2 = army (k + dial) % count with the hero portrait; triple_rotate_left / _right (icon_2 / icon_1) turn the dial (dial + 2) % 3 / (dial + 4) % 3 and choose (0057f110); triple_start_flee (flee_start, 0057ef80): pending → first living from the dial chosen + accepted, else the current chosen again; only for a local side that may switch (0057f190); tooltip FLEE_START_NOT_YOUR_JOG_DIAL / _PRESS_TO_ACCEPT_CHANGE / _PRESS_TO_CHANGE by 0057e6c0 | `TripleRotator` | FIXED |
| Switcher fades | 0057eb20: icon 0 none, others triple_heroes_fade_value (150) unless highlighted, dead triple_heroes_dead_fade_value (63), through vf 0x11c | brightness value / 255 (0 = unchanged); the highlight test (vf 0x40) not used | UNVERIFIED (vf 0x11c semantics) |
| Network triple duel | `CMPDMWaitScreen<CTripleHeroesView>` + host / client logic, `CSetPresets<…SState>`, `CStartDMGame<…SState>` (vtable 00e3bf84, serialiser 00741c80) | not built: the lobby's duel session carries one preset per player | GAP |

