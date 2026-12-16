# Combat audit — sweep 21: rules that cited the fan manual, re-traced in the exe

Per-ID rows merged into `docs/rules/AUDIT_COMBAT.md` by `tools/re/audit/ledger.py` (rows here override sweep 1–20). Exe
references are H5_Game.exe (GOG 3.1) addresses (remote headless Ghidra 12.1.4). Also re-checked and left as they were
(comments now cite the exe): Defile Magic (00c50a30), Seduction (009774a0), Banish (00984a00 case 0x42), Mark of the
Wizard ATB 0.5 (00984a00 case 0x3f → 009879a1..), Last Stand (00a59490), Irresistible Magic (0097d2a0), Death Wail
(0085e610), Tactics (004d8c10), Leadership / Luck (00b4cae0 / 00b4ca10), Vitality (004bc470). Removed as dead code:
Battle.ProcChance / RollProc (the exe's chance is Battle.Proc.cs, FUN_00a59990) and Towns.Allied.

## Core mechanics (not ID rows)

| Mechanic | Status | Exe | Original behaviour | Test |
|---|---|---|---|---|
| Siege buildings per fortification level | FIXED | 00855080 (008550f7, 00855117), 008556a0, 008543c0, 0092f3e0 (type enum) | combatN: the town's buildings are made when TB_FORT (town vf 0x34(1)) ≥ 1; MOAT (5) and BIG_TOWER (4) need level ≥ 2, every other type (walls, gate, LEFT_TOWER / RIGHT_TOWER, MAGIC_WALL) level ≥ 1; nothing needs level 3. The engine had side towers at level 3 only (fan manual p.308) | SiegeTests.FortificationLevelsAddBuildingsPerTheExe |
| Native terrain bonus | FIXED | 008a22f0, 008a4800, 00af1380 (CCombat vf 0x54), 00af2230 (vf 0x64) | combatN: none in a siege with fortifications; by the battle's ground type (combat +0xb8): TT_GRASS Haven / Sylvan, TT_SAND Academy, TT_SNOW / TT_DWARVENMINES Fortress, TT_LAVA Inferno, TT_SUBTERRANEAN Dungeon, TT_TAIGA / TT_WASTELAND Stronghold, TT_BIG_WATER none, all else (dirt, roads, TT_NONE, small water) Necropolis. The engine used the arena table index (roads → water / dwarven / orcish). BattleState.GroundType keeps the ground (duels: the arena entry's TT) | AuditManualSweepTests.NativeTerrainFollowsTheGroundType |
| War machine damage | FIXED | 004bc710 / 004bc780, 004bb8c0 | combatN: the integer factor of the War Machines mastery (index clamped to the list), × hero Knowledge + Attack (vf 0x1c + vf 0x10, IMUL) for the Ballista (id 1) only; the engine multiplied every machine (and rounded a double) | AuditManualSweepTests.OnlyTheBallistaScalesItsDamageWithTheHero |
| Town combat bonuses (SideBonuses) | GAP | — | combatN: the adventure layer's town-building and town-specialisation combat bonuses (Adventure.Siege.cs, BattleState.SideBonuses) still come from DefaultStats TownBuildingBonuses plus the fan manual (p.224-244); not traced in the exe |  |

## IDs

| ID | Status | Exe | Original behaviour | Test |
|---|---|---|---|---|
| `HERO_SKILL_SNIPE_DEAD` | FIXED | 00bc1b90 (00bc1c3f, 00bc1c7d..00bc1d05), 008cf48d | Deadeye Shot: plain strike level +3 (was missing); vs a favoured enemy the plain strike (param 0) becomes max(2·dmg, the target's top-creature health vf 0x1d4) after the Might week and before Offender (00bc1d20), then 008cf270's critical roll may double it; the generic 40 % favoured roll is skipped. combatN: the engine took max(2·dmg, full creature health) after the critical (fan manual p.138) | AuditHeroStrikeTests.DeadeyeShotAddsThreeLevelsToThePlainStrike, DeadeyeShotFavouredDoublingComesBeforeOffender |
| `ABILITY_SET_SNARES` | FIXED | 0098614d (009861f7–00986218), 0085c5c0 | trap power n = max(1, N / max(1, weekly growth)) (integer division); the engine used ceil(N / 25). combatN: the trigger 009bb400 → 009bb340 rolls FUN_00c506f0(N(t), N(g) = power +0x68, {25, 25, 25, 25}) — the Defile Magic roll — with N(t) = [BaseCreature ≠ 0] + tier (vf 0x1c) + max(1, count / max(1, growth)); 1 stop (vf 0x48), 2 → 2 tiles less, 3 → 1 tile less, 4 misfire (setter vf 0x18c(0)). The engine used the fan manual's p.324 shift (5 % steps from a 5 % floor, Rng.Next(100)) | AuditAbilityTestsC.SetSnaresPowerIsStackOverGrowthAtLeastOne, AuditManualSweepTests.SnareRollUsesTheExeTerms |
| `HERO_SKILL_MELT_ARTIFACT` | GAP | 00984a00 case 0x40 (00984ecf..0098508x), 009789b0, 00c0a870 | combatN: the source cited the fan manual p.137. The exe sets the hero's ATB to its current ATB (vf 0x184 +0x1c) − RPGStats +0x688 (ours: 1 − MeltArtifact_ATBUsage) and the heal / resurrection goes through FUN_009789b0 / FUN_00c0a870 and the target's vf 0x1a8 / 0x1d4 / 0x1f4 — not ported |  |
