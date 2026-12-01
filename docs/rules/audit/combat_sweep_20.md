# Combat audit — sweep 20: Imbue Arrow's offer and cell, unit vf 0x20, remaining open rows

Per-ID rows merged into `docs/rules/AUDIT_COMBAT.md` by `tools/re/audit/ledger.py` (fragments are read in natural
order, so rows here override sweep 1–19). Exe references are H5_Game.exe (GOG 3.1) addresses, analysed headless with
Ghidra 12.1.4 (private project copy). Tests: `tests/H5.Combat.Tests/UiE2eFindingsTests.cs` unless named otherwise.

Facts used below. Creature unit vtable 00e4fba4 (interface at object +0x94; every slot a thunk `SUB ECX,[ECX-4]; SUB
ECX,0x94; JMP`): vf 8 = 008aead0 → FUN_008acdc0 (field −0x78, the count), vf 0x20 = 008ae170 → FUN_00a69f00 (field
−0x7c), vf 0x40 = 008ae1e0 → FUN_00a6a040 (fields −0x50 / −0x4c, the cell), vf 0xa0 = 008ae2b0 → 008ae2c0 (this −0x8c:
the position x, y at −0x8c / −0x88). Field −0x7c is a time, only ever raised: FUN_00a6a370 / FUN_00a6c010 take a start
time and a point, add the turn to face it (combat vf 0x108 with the atan2 of the point − position, FUN_004b45e0) and keep
the larger; FUN_00a69f10 returns max(−0x44, −0x7c); FUN_00988860 reads vf 0x20 of its temporary caster as the end of
the cast (max with FUN_00984a00's time). So vf 0x20 is when the stack's last action ends — for a dead stack, its death.

## Core mechanics (not ID rows)

| Mechanic | Status | Exe | Original behaviour | Test |
|---|---|---|---|---|
| `Imbue Arrow: the offer and the imbued cast's cell` | FIXED | 0097c320 case 0x3e, 00a34a50, 0053ded0, 00542f40, 008d6670, 0097ea20, 008ae1e0 → 00a6a040, 004e6570 | the hero entry 0x3e is offered while any entry of the hero's list (vf 0x248) passes vf 0x220 (castable now: a charged wand or cost ≤ mana) and FUN_00a34a50; the book listener only adds FUN_00a34a50 to the usual enable test (0053ded0), so the spell already imbued is offered again and there is no once-per-turn limit — the engine allowed one change per hero turn, hid the current spell and offered spells the hero could not pay for. The combat AI's entry walk (008d6670) skips entry 0x3e: the AI never imbues (ours offered it to both AIs). The imbued cast is aimed at the struck stack's vf 0x40 cell (FUN_004e6570 +0x1c / +0x20), its footprint's maximum corner: for a 2×2 stack Pos + (1, 1), where the engine used Pos (an area spell's centre moves by one cell) | UiE2eFindingsTests.ImbueArrowOffersEveryCastableImbuableEntry, UiE2eFindingsTests.ImbuedCastAimsAtTheBigStacksStoredCell |
| `Unit vf 0x20: corpse under the cursor and Guardian Angel's stack` | FIXED | 00b3db60, 00988860 (caller's pick), 008ae170 → 00a69f00, 00a6a370, 00a6c010, 00a69f10 | both take the dead stack with the largest vf 0x20 (strictly larger replaces: first on ties) — the time its last action ended, so the one that died last. The engine took the largest initial count · power. Now `Unit.DiedOrder`: a death stamp shared by the stacks one blow kills. The death routine FUN_00a6fa50 raises vf 0x20 (object +0x38) only to the HIT time (00a6fa5d..00a6fa6e); the "death" clip's length (FUN_008b7f10) is added to the hit time into +0x70 (00a6fbc0..00a6fbd0, 00a6febf..00a6fecf — read by FUN_00a69f10 = max(+0x70, +0x38), not by vf 0x20), so the clip lengths do not order corpses: a blow's deaths tie and the first in list order wins. A moment (`Battle.BeginMoment`) spans one strike's target loop (00a673c0), one spell's resolution (the area resolvers FUN_0085e7c0 / FUN_0085edb0 deal every amount at the cast's one time, 0085eaa0) and the area abilities (Explosion, Death Wail, Scatter Shot, Storm Strike's chain); was: a counter per death, so the last stack in the engine's damage order won. Not modelled: a stack whose last action ended after the killing blow's time (vf 0x20 keeps the larger) | UiE2eFindingsTests.GuardianAngelRaisesTheStackThatDiedLast, StacksKilledByOneBlowTieAndTheFirstInListOrderIsRaised |
