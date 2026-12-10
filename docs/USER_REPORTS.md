# User reports (backlog)

Things the user noticed while playing. Each is only a pointer that something differs from the
original: the fix must come from the exe and the original data (see docs/AGENT_RULES.md), never
from the description. Move an item to "Done" with the commit when fixed.

## Open

(none)

## Done

30. **Fog of war leaks** ("the fog doesnt hide things that make their own light … I can tilt the camera and I can
    see the outline of stuff"): the exe darkens particles on the CPU — every particle colour, alpha included, is
    sampled with the fog-of-war value at the effect's position (per particle with PerParticleFog) and a quad left
    without colour is not drawn (00bf4e80, the transparent renderer's query 00cf9a80) — and an effect's models are
    model surfaces scaled by the same value in the vertex shader. Ours drew every effect at full brightness: the
    possession-marker glows and flags, artifact and object effects shone in the unexplored black, and from a tilted
    camera the glows outlined the black scenery standing in front of them. Now particles, effect models, the hero
    selection symbol and the route marks fade with the fog like everything else (Vulkan and the browser's WebGL 2
    renderer). The exe does not hide or cull objects in the fog (only the cursor / highlight skip them, 004fbfe0):
    black scenery against explored ground, the sky or a sunbeam is the original's look — commit "render: fog of war on particles, effect models and marks".
    Open: nothing known. Ledger: docs/rules/ADVENTURE_RENDER.md "Fog of war".

29. **Kingdom overview, hire screen creature page, map start** (coordinator's list after report 28): the kingdom
   overview's per-hero Inventory / Skills sent show_hero_artifacts / show_hero_abilities with no handler, and the
   Towns / Heroes buttons never got their states. Now as the exe (005b4350 / 005b8510 / 005b2230): each hero view
   switches between the inventory (worn artifacts by doll position, backpack) and the abilities (specialization,
   skills, perks) per hero, Towns / Heroes are in state 1 on the list shown and enabled only for the other; commit
   "kingdom overview: hero views switch Inventory / Skills …". The hire screen's Creature info page (town and map
   dwellings) showed only the picture, name and count: it now shows the selected creature as the creature info
   window does, without a hero (006de3c0 → 0078e870), with Buy / Hire all disabled on that tab; with nothing selected
   the exe fills nothing either. Checked: the hero screen Biography's "Experience:" over the header is the exe's own
   placement (AUDIT_UI "HeroInfo 'Experience:' label", MATCH; also the tavern hero panel); the map start centres the
   camera on the selected hero's tile (A2M1: her tile at the exact screen centre, stock and MMH55) — in A2M1 her
   model is hidden under the castle-wall object on that tile, the exe's turn-start camera focus is not traced (GAP).
   UI sweep follow-ups (MMH55): the tavern hero screen's bookmarks switch pages (input test, PASS: fixed by report
   28); the Creaturepedia "HT" buttons have no commands in the data (nothing to do); a meeting war machine click
   swaps that slot (`SwapWarMachinesCmd`): with the same machine on both heroes nothing changes (not re-run).

29. **Hero screen: "Experience:" over the header, a perk shown twice:** the Abilities page listed the class skill as
   its first row and dropped the last skill, an upgraded skill moved to the end of the hero's list (so rows and the
   racial row changed places after a level-up), and class perks were stored as skills — all now as the exe (006c3790,
   006c74a0, 00b57ab0; AUDIT_UI "Abilities page", "Hero's skill list order", "Perk types"). Every page of the hero
   and meeting screens checked with five expert skills, all perks, 30 artifacts and a full army, stock and MMH55: no
   duplicate or clipped entry left. NOT changed: the "Experience:" label. Its data places it at y 138 of HeroInfo
   (instance position 132,36 on the shared EPA_HIGH_END: 00a500c0 merge, 00a4d630 case 2), over the page header, and
   no code hides or moves it (006bf580 / 006bed90); a screenshot of the original showing it elsewhere would be needed
   to overturn the trace. Re-traced 2026-12-10 against "HIGH_END measures from the far edge" (which would give y 66): refuted — the exe adds the
   position (00a4d630 case 2, FADD), and 49 other high-end windows in the data have negative positions that only stay inside
   their parents that way (scroll bars −4, the options' Accept −61). The 66 comes from the HeroScreen2 → 3 edit, which swapped
   the Name / Description heights (26 ↔ 66) and left the old position; nothing in the hero screen code touches the label
   (AUDIT_UI "HeroInfo 'Experience:' label", "Child order"). Left as the exe places it; hiding or moving it would be a
   deviation for the coordinator / user to decide. The hero screens now use the exe's virtual screen (768 high: 1.406× at
   1080p, "Interface scale: Original"), so the pages are no longer small and pushed into the corner.

28. **Hero screen pages** ("when i double click the player, only the first page works … i can't go to the hero's artifacts
   or spells"): reproduced off-screen (stock and MMH55 A2M1, double click on the hero, then the bookmarks): every bookmark
   click reached its button and did nothing. The bookmarks are AutoChangeState = false and only their state 1 sends
   "bookmark" (state 0 is the Active picture, no commands); the exe (006c2710) sets the shown page's bookmark to state 0
   and the others to 1 (vf 0xc(!shown)). Ours set it the other way round, which went unnoticed while every click advanced
   the state, and broke when AutoChangeState was honoured (f2cf374). Now as the exe; the hire screen's tabs (town and map
   dwellings: Creature info, the caravan tabs) had the same fault — never set, so their data state 0 did nothing — and now
   follow 006e0b70 / 006dee30. Checked: every page from the map double click, the hero list portrait, the H / S keys and
   W / S paging, Inventory (Cast opens the spell book), stock and MMH55 (whose single screen hides Skills by data);
   test `InstallTests.HeroScreenBookmarksSwitchOnlyFromTheirSecondState`, input test `expect:page=NAME` — commit
   "hero screen: bookmark states per H5_Game.exe 006c2710, hire tabs per 006dee30 (user report 28)".

6. **Browser — data picker page:** the first screen (choosing the game files) was very hard to read; now readable and
   themed like the game — commit 68ec3be ("Web: game-themed, readable game-files page; F11 goes to the browser").
7. **Browser — F11:** the game captured key input, so F11 full screen did not work in the browser; F11 now goes to
   the browser — commit 68ec3be.

5. **Town hire screen double click:** traced again in the exe: the double click is CHireItem's IClickNotify slot 1
   006d8a40 — with the row flag +0x3c (1 for the hire_window rows, 006df6d0 → 006ddb60) it presses the dial's Buy
   (vf 0x174(2)) with the dial's count; the first click of the pair (slot 0 006def90 → 006de370) selects a new column
   with the count at its maximum, but leaves the selected column alone, so a count set with −/+ is what gets bought.
   Ours reset the count to the maximum on every click; now as the exe in the town, caravan and map-dwelling hire
   screens. The double click itself bought in every off-screen run (desktop, `--dblclick=` sends the OS's
   press / release / double-click press); the user's failing case is still not reproduced. Seen while testing: on
   MMH55 A2M1 / A2M2 a script message box "+N Mana" reopens endlessly (83 in 40 s, ScriptUiBridge message_box), which
   covers every screen — commit "town: hire click keeps the selected column's count, double click buys it (user report 5)".

1. **Victory/defeat screen** (combat results): the outcome and experience lines were one text block drawn over
   the container; now DescriptionText / DescriptionExp are filled separately and added as items of the HeaderCont
   scrollable container, which stacks them (exe 005836a0 → container slot 8; init 00581a70) — commit "combat
   results: stack DescriptionText/DescriptionExp in HeaderCont".
2. **Start-of-week message:** a week without a creature passed no picture, so the stock Box0p's Face stayed
   empty; the exe (009946e0) uses the RPGRoot texture TEXTURE_INFO (UI/MessageBox/Message) then. (MMH55's Box0p
   has no Face window, so there the box shows no picture at all, as in MMH55.) — commit "adventure: start-of-week
   box shows TEXTURE_INFO for non-creature weeks".
8. **Cursor over a castle's entrance:** we tested a hero standing on the tile before the town and could not pick hero
   models, so a town gate with a hero in it showed the finger. Now as the exe: heroes are model-picked like objects
   (005913b0); 00600e70 tests an allied town in the pick first (OWN_TOWN, with or without a selected hero), then a
   picked hero (the selected one → finger, else meet / attack); the tile fallback follows 00cea350 (object standing on
   the tile or with it as an entrance, then heroes, then the object covering it). Clicks use the same pick — commit
   "adventure: hero model picking and the exe's pick order for the cursor (user report 8)".
9. **Combat spell book:** looked greyed out because the book used Godot PBR lighting with a guessed sun; it is now
   lit by its own AmbientLight record (SpellBookDesc Light) with the original formula, in the desktop and browser
   renderers. The mana bookmark text is drawn into its own 128×128 texture at (6.4, 16) as in the exe (00685380), not
   the 512×256 spell outliner, so it is four times larger — commit "spellbook: original lighting from its
   AmbientLight record, mana mark in its own 128x128 texture".
12. **Browser — bug reports:** "Report a problem" in the page (faded button bottom-right, F9, `?report`;
   `wwwroot/h5report.js`): text + optional canvas screenshot, newest save and console log tail, plus build,
   browser and current scene/map (`globalThis.h5game` from WebProbe). Stored by `tools/web/report-server`
   (one folder per report; read-only list at `/api/reports/view`); deploy steps in docs/WEB_BUILD.md,
   "Bug reports" — commits "tools/web/report-server: bug-report receiver …" (5aebbf7) and
   "web: Report a problem dialog …".
16. **Start of combat:** both heroes and the war machines now stand where the exe's setup puts them
   (hero FUN_00c56b90 for each army: the far-row border square behind its own army — attacker left, defender
   right; machines FUN_00c551f0: border columns, rows from table 00e8e010, 2×2 Ballista / Tent / Catapult by
   CombatSize). Before, both heroes were at the left border and the attacker's stood inside its Ballista.
   Both heroes are shown in duels too, as in the exe — commit b985569 "combat: war machine / hero stands …".
18. **Attacking war machines:** the engine allowed it, but the combat screen only picked cells inside the 12×10
   grid while the machines stand on the border cells; the pick now covers the bordered field like the exe's
   world → cell (FUN_00af15a0, no bounds test) — commit b985569.
20. **Griffin Battle Dive:** the take-off left the griffins standing on the field (nothing seemed to happen until
   their next turn); now specability1 plays and they leave the field, and the finish shows them landing with
   specability2 and the strike (exe FUN_008a9220 cases 0x9a / 0x9b). The ability button, target click and the
   AI's use were checked in duels — commit b985569. Not traced: the exe's target rule for 0x9a (ours: any cell).
10. **Troops' marks in combat** (combat half of 10) **and 17. combat hover highlight:** no ring or base marker
    under every stack turned up in the exe's selection code (0055c480 / 0055c6a0); its per-stack marks are the grid's select quad under the acting stack and
    aimable quads, plus a glow on the stacks the hovered action affects: the selection state's unit list (filled by
    the attack / shot / spell builders) is drawn each frame with CombatSelectionDesc SelectedCreature
    (0.396, 0.220, 0) — the model's visible surface with the colour added, then eight passes pushed out by
    k × ui_combat_hilight_radius (0.03), k = 2..9, adding colour × 0.08 around the silhouette (0055c6a0, 008f71b0).
    Hovering a stack with no action on it highlights nothing beyond its movement range (kind 7). Now the attacked
    / shot / spell-targeted stacks get that tint and glow — commit "combat: hovered action's targets glow in
    SelectedCreature". (The browser renderer adds the glow in sRGB, so it looks brighter there, closer to the
    exe's gamma-space add.)
11. **Minimap icons:** objects were coloured into the terrain tile by tile; now the exe's icon layer (005acd80:
    172×172 layer, transform 005ac8d0, blit 00c1cae0) draws the MinimapTextures icons — Town_/Mine_/Object_ in the
    owner's colour (0 = neutral) for flagged objects, UnderworldExitEnter, Town_1 for the citadels, caravans, Hero_ — and
    the terrain shows the map without its border — commit "adventure: minimap icon layer". The flagged-object set is
    now the exe's (RTTI IAdvMapFlagged + map loader 0041d360: Den of Thieves added, Shipyard removed) — commit
    "adventure: flagged set, stored hero route, network duel arena". Open: icons are masked by the explored tiles
    (the icon layers have no explored test; the masking step is not traced), ships have no owner, and the world list
    drawn as Object_%d (vf 0x84) is not identified.
10. **Ownership marks on the adventure map** (adventure half of 10): flagged objects now carry the possession marker
    of CAdvMapFlagged 00452320 — the PossesionMarker effect of the owner's colour scheme (UI/RefTables/
    PlayerColourSchemes) for the owner's race (TownType − 3, else 8; no owner: the neutral _BuildingFree_S glow) at the
    object's PossessionMarkerTile turned by its rotation; it is replaced when the owner changes — commit
    "adventure: possession markers on flagged objects". The flagged set follows the exe (Lighthouse and Den of
    Thieves are the only flagged buildings; a Shipyard is not flagged) — commit "adventure: flagged set, stored hero
    route, network duel arena". Open: ships are flagged in the exe but our boats have no owner, so they carry no marker.

4. **Adventure map creatures:** neutral stacks now follow the exe — the stack-count generator 004ee750 (Respawn
    MonstersMin/Max, √tier × growth, random-upgrade sub, downgrade ×2, custom Amount..Amount2, x87 chop), the
    CountCoefs difficulty scaling when a monster enters the world (004ef500, also for custom amounts, not with
    DoesNotDependOnDifficulty) and the weekly growth with its hundredths remainder (004eec20) — commit "adventure:
    neutral stack sizes, difficulty scaling and weekly growth from the exe". Creature-week monster spawns (009919a0)
    and the difficulty scaling of script-created monsters are in since commit e2357cf (CreatureWeekSpawnTests pass on
    stock and MMH 5.5; both use MonsterProbabilityPerCell 0.002 and MMH 5.5 adds no scripted spawns, so the two
    differ only by their creature data). Open: the RNG stream is ours.
13. **Fog of war outlines:** the sunbeam/cloud cards over the unexplored black blended in linear space and were ~2×
    brighter than the exe's gamma-space blend, outlining the black scenery behind them; they now blend in gamma
    space (A2M1: 48–64 → 22–31 levels over black) — commit "render: sunbeam / cloud cards blend in gamma space like
    the exe". Unexplored geometry itself stays black as in the exe. Open: distance fog on these cards (FOGENABLE
    traced to a material byte, see ADVENTURE_RENDER; the xdb field behind it is not identified), overlapping cards add in linear space.
15. **Duel setup screen:** the hot-seat duel screen now works as the exe's (00733680 / 00732930 / 007447f0): "Hot-Seat
    Chess Mode", one page per player with Next/Start and Back/Previous, the arena selector with the arena picture and
    town background (the pink boxes were the additive highlights over bare parchment), the chosen arena used in the
    battle — commit "ui: hot-seat duel screen as the exe's". The network duel screen now has the same arena selector
    (007447f0, shared by all four duel screens): the host picks, the choice travels with the room settings and the
    battle is fought there — commit "adventure: flagged set, stored hero route, network duel arena". Open: whether the
    guest's selector is disabled (ours: disabled, showing the host's arena) is not traced.
3. **Moving troops:** the army screens now follow the exe's drop handlers (town 00615670, hero screen 006c5e60,
   garrison 00652b70, meeting 00649e70): a stack dropped on the same creature merges whole into it — inside one
   army too (it used to exchange the two stacks) —, anything else moves or exchanges; Shift opens the stock Split
   Army window with the exe's split controller (opens only for an empty slot or the same creature; the value is the
   target's new size, starting at half rounded up; Edit / Cell / slider; a hero keeps one creature), now also on the
   garrison and caravan screens. Drops into empty town slots worked in off-screen runs (hero ↔ garrison, inside a
   row, click-click); no failing case was found — commit "army screens: merge, split window and keys per the exe".
14. **Keyboard shortcuts:** Space (MB_Move_Hero) had nothing to move once a route was partly walked: the hero now
   keeps its route (shown again when selected and at the start of its turn) and Space also wakes a sleeping hero
   (00599bd0 → 006049d0); L opens the mission log tab (0058c790), W / S page the hero screen (006c3160 / 006c31c0)
   and a page key on its own page closes the screen (006c1f70). Every binding of the adventure, town, hero and
   combat sections was checked against our handlers (AUDIT_INPUT). Browser: the game only gets keys while its
   canvas has the focus (Godot cancels Space / Tab defaults there); the data picker now hands the focus back to the
   canvas — same commit. The route is now the hero's stored tile path as in the exe (CSetWalkPathCmd 004308f0,
   saved as chunk 9 of 008e6190), kept in the save — commit "adventure: flagged set, stored hero route, network duel
   arena". Open: Ctrl+1–8 / Ctrl+T may stay with the browser.
   Note (key bindings source): the exe has no built-in bindings and no cfg in its paks; a new profile gets copies of
   profiles\default_profile\user_a2.cfg / input_a2.cfg (00834a30) and start-up executes the profile's input_a2.cfg,
   or default_profile's when the profile has no user_a2.cfg (008352a0 → 00834200). We now do the same with
   user:// profiles (IndexedDB in the browser): the copy is made when a profile is created or first used, so a
   browser that once saw the game folder keeps its keys on later .pak-only visits. A browser session with only the
   .pak files and no earlier copy still has no keys (as the exe without the file); the .pak picker now also takes
   `input_a2.cfg` (placed as profiles/default_profile/) and says so — commit "input: key bindings per profile as the exe".
19. **Combat graphics glitches:** the select marks now draw over the overlapping movement / target quads in the exe's
   order (material Priority → render layer 0x1f + priority, 00899720; Select.xdb / select_2.xdb = 1, others 0) and sit
   0.05 above the cell (0055bb60) — commit "combat grid: select marks drawn after the other marks". The cyan blobs under a
   Deflect Missile target are the spell's effect particles: the scene frame FUN_00a91900 (the call at 00a91c00) draws the
   whole material queue first (00465040 → 009ba810 → 009ba6a0, the grid's layer 0x1f + priority among it) and only then
   the particle pass (0087ed90 → 0087e7e0 → 0087e220; 00a904d0 only fills the batches), so particles are always over the
   grid. Our particle material now has the top render priority — commit "combat sweep 19: particles after the material
   layers, Summon Other destination". (The browser renderer's brighter grid fill is not investigated.)
25. **Hero after attacking:** "sometimes after the hero attacks he freezes somewhere in the battlefield". Reproduced in
   off-screen duels (2,3 and 6,7): after a ranged strike ("rangeattack") or a spell ("cast") the hero character held
   the clip's last frame at its stand (the exe's border square, inside the bordered field) for the rest of the
   battle — the stacks' return to idle (FinishAttack) never covered the heroes. The melee strike character (shown on
   the target) was already hidden after its clip. Now a hero goes back to idle00 when any one-shot clip ends, with the
   any→idle combat_anim_blend cross-fade (exe 0054d700); `--hero-after-screenshot=N:PATH` captures 4 s after the Nth
   hero strike / cast — commit "combat: the hero returns to idle after a strike or cast".
26. **Triple Shot ballista prediction** ("only shows the damage of the first shot"): the exe's attack prediction
   (00a63020) multiplies each target's min/max damage by the shots of a Ballista (attacker vf 0x7c war machine, type
   +0x1c == 1; shots = vf 0x1c0 = 00a75bf0) before counting kills (00a635ba..00a635d8) and passes attacks_count 1, so the
   box is the plain "Attack. Damage: a-b (Kills: c-d)" with the summed damage, never "x N" (00a637c7). We showed one
   shot's damage with "x N"; now as the exe. The ballista already fires 00a75bf0's count of shots in one action (1;
   Triple Ballista 2; Ballista perk +1; Ring of Machine Affinity +1; WarMachineAuditTests) — commit "combat prediction:
   a Ballista's shots summed into one attack per H5_Game.exe 00a63020".
27. **Auto-combat** ("the auto combat seems to jump around and skip"): reproduced in off-screen duels with auto-combat
   on (`--autoplay-turns`, the same path as the HUD toggle): the event order was right (one command per turn, played
   in full before the next), but every turn's AI decision (the original AI, 50–950 ms per decision natively, far more
   in the browser) ran on the render thread, so the picture froze and then caught up — the camera's return flight
   after a fight camera jumped ~20 units in one frame, moves started a cell ahead. Auto-combat makes this happen on
   every turn instead of only the computer's. The exe's toggle (0054b930) only hands the side to the AI controller,
   whose command goes through the normal command path at turn start (0054b650 → FUN_00559c80), as ours does. The
   AI now thinks on a copy of the battle on a worker thread (`PendingDecision`, sync in the browser build, which has no
   threads) and its command is used only for the position it was decided for; frames over 40 ms in the same duel went
   11 → 1 (PendingDecisionTests) — commit "combat: AI turns decided off the render thread (user report 27)".
   The adventure battle's computer side (AdventureCombatSession.Tick) still decides in place.
21. **Moving 2×2 troops by one square** ("hovering either of the squares one up would move the troop one up"): the exe
   (00548270 move branch → FUN_00576630 / FUN_00c53160) snaps the cursor cell to the first anchor (the stack's high
   corner) cursor + (dx, dy), dx outer, dy inner, the stack has a path to — over empty ground, its own cells or a
   friend's. We took the destination whose top-left was the hovered cell (the row above moved a 2×2 by two or
   diagonally) and only over empty cells. Now as the exe: the cell above the high corner, and at the left edge either
   cell above, moves it up by one, as does its own high corner (captures mv_upR / mv_upL / mv_own) — commit "combat:
   move destination and attack position from the cursor per H5_Game.exe". Not ported: the exe's cursor point over a
   stack is the model hit (it then takes that stack's nearest cell); ours is the ground under the cursor.
23. **Attack direction from the cursor:** the exe (FUN_00547e50) takes the ring of attack positions round the target
   (00b3d010, counter-clockwise from +x), the sector of the cursor's angle round the target's centre (00544230,
   0053e570), that position if the attack from it is valid, else the nearest valid one round the ring; the sword cursor
   is that direction less the camera yaw in 8 sectors (00540ef0). We matched screen directions instead. Now as the exe
   for every size pair (captures at_W / at_N / at_NW; CursorTargetingTests) — same commit.
24. **2×2 spell target half green, half blue:** the exe marks a unit spell target only with the aimable double quad all
   valid targets get (0055c480 / 0055bf10); affected cells (kind 4) come only from area spells (00548270 → 0097a530).
   We also put affected marks on the target's cells, which the double quad does not hide. Now one quad (capture
   sp_target); the same for shot and melee targets — same commit.
22. **Imp gating** ("I should be able to choose where to gate and the imps should go there after some turns"): the
   engine gated at once onto the free cell nearest the caster. Now as the exe (combat_sweep_19g.md): the Gating
   button arms a cell target (cast test 00860ce0: the caster's footprint free, own cells allowed, not on a stack still
   gating in); the cast 00861840 creates the stack at that cell off the field (placement state 1) with the gating mark
   GATING_CIRCLE1x1/2x2; it arrives at its own first turn start (00bbb390: that cell, else the nearest free one) and
   does not act that turn. Eligibility tier ≤ 2 × Gating mastery (00c54f50), one charge (SpellPoints2), none for the
   gated stack; the AI picks ring cells round the field's units (008d28e0). Checked in off-screen duels (Veyer vs
   Wing Commander): target cursor, mark, arrival — commit "combat: Gating …".
