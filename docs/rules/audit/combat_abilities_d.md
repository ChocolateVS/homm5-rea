# Combat audit — creature abilities, part D (attack patterns, strike helpers, remaining passives)

Per-ability rows merged into `docs/rules/AUDIT_COMBAT.md` by `tools/re/audit/ledger.py` (this fragment sorts after
parts A–C, so its rows override theirs for the same ID). Exe references are H5_Game.exe addresses (Ghidra 12.1.4).

## Attack patterns (FUN_00a62030, FUN_008aa990, FUN_00a5b630)

The exe has no ability test for Six-Headed, Three-Headed, Spray, War Dance, Whirlwind, Cross Attack, Fire Breath or
Acid Breath: every strike asks the attacker for a PatternAttack (creature vf 0xb8 = FUN_008aa990) and, when one is
returned, builds the victims from it (generic branch of FUN_00a62030):

* **Which pattern** (FUN_008aa990(ranged, cells walked, acid flag)): a creature whose definition has shots
  (def +0x4c) uses its pattern only for ranged strikes, any other creature only for melee strikes; Champion Charge with
  more cells walked than ChampionChargeMinimalDistance → DefaultStats ChampionChargePattern; the Acid Blood call →
  DefaultStats AcidicHydraPattern; otherwise the creature's own `PatternAttack`. Before that, FUN_00a62030 sends a
  ranged MAGIC_ATTACK, LIGHTNING_BREATH, RAINBOW_BREATH and a melee FLAMEWAVE to their own branches (special 0xb8 too);
  CRUSHING_BLOW uses the pattern with its own victim rule FUN_00b3d910 (kept as the engine's rule, not compared).
* **Anchor**: melee — the attacker's cell, ranged — the aimed cell (00a674f0–00a6757c). The exe's cell of a stack (vf
  0x40) is its footprint's maximum corner: a 2×2 stack covers pos−1 … pos (FUN_00b3d3f0, FUN_00b3d4e0; every 2×2
  pattern ring is centred on (−0.5, −0.5)). The engine's `Pos` is the minimum corner, so exe cell = Pos + size − 1.
  The engine aims a shot at the target's exe cell (the exe takes the cell from the attack context; for a large target
  hit through the UI this may be another of its cells — not traced).
* **Victims per rotation**: pattern cells + anchor, stacks covering them cell by cell (FUN_00b3d720); enemies only
  (FUN_00b3d850 with the opposing side) unless DamageAll (FUN_00b3d960: both sides); the attacker itself removed.
* **Rotation** (FUN_00a5b630): first the rotations containing the main target — the one with the MOST victims wins,
  ties go to the smaller angle |fmod(AngleRotateTo·0.017453292 − θ + π, 2π) ∓ π| (θ = atan2 from the anchor footprint
  centre to the main target centre, FUN_00a58b60), first one on equal angles; if none contains the main target, the
  non-empty rotation with the smallest angle (ties: more victims). No rotation with victims → the main target alone.
  RotateToMainTarget only moves the visual position.
* **Damage**: every victim is struck with its own roll; the blow is ×max(0, DamageToMainTargetCoefficient) for the
  main target, ×max(0, DamageToOtherTargetsCoefficient) for the others (truncated, 00a67bf3). The main target is not
  struck when the chosen rotation leaves it out (fallback rotation).

Consequences against the former engine rules: a 2×2 target fills the two cells in front of a 2×2 attacker, so
Gold/Green/Black/Red/Deep/Fire/Magma dragon breaths, the Lava Dragon's AcidBreath pattern and Champion Charge reach
nothing behind a large target; the Bloodeyed Cyclops' BloodEyeBeam and the Hydra's half circle are applied (they had no
engine rule); three-cell patterns take the rotation with the most enemies.

| ID | Status | Exe | Original behaviour / note | Test |
|---|---|---|---|---|
| `ABILITY_SIX_HEADED_ATTACK` | MATCH | 00a62030, 008aa990, SixHeadedAttack.xdb / Chaos_Hydra.xdb | the 12-cell ring around the 2×2 hydra, one rotation, DamageAll = false, coefficients 1: every adjacent enemy — the engine's rule gave the same victims; now taken from the data pattern | AuditAbilityTestsD.SixHeadedHitsEveryAdjacentEnemyButNoAlly |
| `ABILITY_WHIRLWIND` | FIXED | 00a62030, 00a5b630, HalfCircleLargeAttack.xdb | 12 rotations of a 6-cell half circle around the 2×2 Kshatri; the rotation holding the target with the most enemies is struck (ties: closest to the attack direction) — engine hit every adjacent enemy in the half plane facing the target | AuditAbilityTestsD.WhirlwindTakesTheHalfCircleWithTheMostEnemies |
| `ABILITY_CROSS_ATTACK` | FIXED | 008aa990, 00a62030, CrossAttack.xdb | the Flame Mage's pattern (aimed cell ± 1 orthogonally, enemies only) for its shots only (shooter definition → ranged pattern); around the aimed cell, not around every cell of a large target — engine took the four neighbours of every target cell | AuditAbilityTestsD.CrossAttackIsTheFlameMagesShotPatternOnly |
| `ABILITY_THREE_HEADED_ATTACK` | FIXED | 00a5b630, Cerberius.xdb / FirebreatherHound.xdb / Hydra.xdb | 8 rotations (Hydra: the 12-rotation half circle): of the rotations containing the target the one with the most enemies is used, not the one facing the target — supersedes the part-A row (angle choice) | AuditAbilityTestsA.ThreeHeadedPicksTheRotationWithTheMostVictims |
| `ABILITY_SPRAY_ATTACK` | FIXED | 00a5b630, Sprite.xdb / Pixie.xdb / SprayAttack.xdb | as Three-Headed (most victims) | AuditAbilityTestsA.ThreeHeadedPicksTheRotationWithTheMostVictims |
| `ABILITY_FIRE_BREATH` | FIXED | 00a62030, Deep_Dragon_Pattern.xdb, FirebreatherHound.xdb | dragons: (1,0),(2,0)-style lines from the 2×2 dragon's exe cell, 12 rotations, DamageAll = true — a 2×2 target covers both cells, so nothing behind it burns; Hound: its own pattern (part A) | AuditAbilityTestsD.LargeTargetsBlockTheCellBehind |
| `ABILITY_ACID_BREATH` | FIXED | 00a62030, Gold_Dragon.xdb / Green_Dragon.xdb | the pattern's second cell is the cell behind a 1×1 target only (a 2×2 target fills both); DamageAll = true | AuditAbilityTestsA.AcidBreathHitsOnlyTheCellBehindTheTargetIncludingAllies |
| `ABILITY_CHAMPION_CHARGE` | FIXED | 008aa990 (008aaa0d–008aaa2f), ChampionCharge.xdb | ChampionChargePattern when walked > ChampionChargeMinimalDistance; its (1,0),(2,0) cells from the 2×2 champion's exe cell reach behind a 1×1 target only | AuditAbilityTestsA.ChampionChargeNeedsMoreThanTheMinimalDistanceAndHitsAllies |
| `ABILITY_WAR_DANCE` | MATCH | 00a62030, War_Dancer.xdb | one rotation of all 8 neighbours, DamageToOtherTargetsCoefficient 0.5 — same victims as before, now from the data |  |
| `ABILITY_ACID_BLOOD` | FIXED | 00a673c0 (00a683ff–00a6859d), 008aa990 (008aaa51), 00a62030, AcidBlood.xdb | for every struck target with ACID_BLOOD on a non-ranged strike other than the Pack Dive finish (0x15b) — retaliation strikes included — the hydra runs AcidicHydraPattern from its own cell with the striker as main target (12 four-cell lines, DamageAll = true, so its own stacks on the line are hit); every victim takes (D + E) / 4 truncated (CDQ/SAR), D = the hydra's damage against it (FUN_00a597a0 roll, FUN_00a5c790), E = Elemental Chains (FUN_00977e60, not implemented for physical strikes in the engine: 0). Engine: the striker only, ×0.25 inside the attacker stage, never on retaliations. The luck argument of the 00a5c790 call is not identified (1 used) | AuditAbilityTestsD.AcidBloodSplashesTheLineThroughTheAttackerAndOnRetaliation, AcidBloodIsAQuarterOfTheHydrasDamageTruncated |
| `ABILITY_LIGHTNING_BREATH` | FIXED | 00a62030 (Lightning branch), 00b3d560, 00a673c0 (00a67b2c–00a67ba5) | targets: the main target plus the enemies next to it (FUN_00b3d560, FUN_004e5750 drops the attacker's own); outside retaliations one base roll is divided by the number of targets (main included) and each target is struck with that share; a retaliation strikes every target with its own full roll — engine gave the main target its full damage and the others 1/(n+1) of theirs | AuditAbilityTestsD.LightningBreathSharesOneRollAmongAllItsTargets |

## Strike helpers and passives

FUN_00a64120 runs after every melee strike (FUN_00a64830, inside the strike loop and before that strike's retaliation)
and after every melee retaliation strike (FUN_00a646b0), when the struck target is alive: Lizard Bite unless the strike
was a retaliation, then Pack Hunter if the striker has PACK_HUNTER. Both go through FUN_00a63e90(ability): every stack
of the striker's side with the ability, not on the target's side, adjacent to the target (FUN_00b3d3f0), neither the
striker nor the target, and not disabled (FUN_004e4a20: Blind 0x13, Frozen 0xc9, Sabotage 0x14a, Sleeping Strike 0x150,
Seduce 0x148) makes one full strike (FUN_00a673c0 with its no-luck flag: luck ×1, pattern and on-hit effects as usual,
no retaliation, no further helpers). Lizard Bite strikes carry special 0xb5 (SPELL_LIZARD_BITE_HIT: ×0.5, Riders
specialisation ×(1.2 + 0.01·level), FUN_00a58de0); Pack Hunter strikes have none. Not compared: the exe runs the
Cowardice reaction (FUN_00a629b0) before the helpers, the engine after them.

| ID | Status | Exe | Original behaviour / note | Test |
|---|---|---|---|---|
| `ABILITY_LIZARD_BITE` | FIXED | 00a64120, 00a63e90 (00a63f18–00a63f35: special 0xb5), 004e4a20, 00a58de0 | as above — engine: once after the whole attack (not per strike), luck rolled, any helper state allowed, an ability strike instead of a melee strike | AuditAbilityTestsD.LizardBiteJoinsAnyAllysStrikeWithoutLuckUnlessDisabled |
| `ABILITY_PACK_HUNTER` | FIXED | 00a64120, 00a63e90, 00a646b0 | as above: after every strike AND after the wolves' retaliations, any stack with PACK_HUNTER (not only the same creature), no luck; skip only the FUN_004e4a20 states — engine: once after the attack, never after a retaliation, same creature type only, skipped stunned (not frozen/sabotaged/seduced) helpers | AuditAbilityTestsD.PackHunterAlsoFollowsARetaliation |
| `ABILITY_TREACHERY` | FIXED | 008a0b60 (vtable 00e4fe9c slot 0x68) | once (flag +0x80): count / reference (initial count, ≥ 1) &lt; threshold, threshold single precision = (float)(Treachery × 0.01) − level × GoblinKing_TreacheryBonusPerLevel when the stack has SPELL_SPEC_GOBLIN_KING (0x13b, +0x20 = level); the ratio is compared in extended precision with the float threshold, so exactly 30 % (0.3 &lt; 0.300000012f) defects; the traitors lose Hypnotize (0x14) and Seduce (0x148). Engine: double threshold (30 % stayed), effects kept | AuditAbilityTestsD.GoblinsDefectAtExactlyThirtyPercent |
| `ABILITY_ELDRITCH_AURA` | FIXED | 008a4b70 (flag 0x1000, 008a4ee8 / 008a4f2a), 00b3b330, 00a62030 | flag 0x1000 when an adjacent stack of EITHER side (the enemy and the ally neighbour lists, not the stack itself; the text says "friendly") has the aura; a MAGIC_ATTACK shooter cannot shoot a flagged stack at all (FUN_00b3b330 returns 0 → not a legal target) and its magic line skips flagged stacks — engine: only allied neighbours and the mage itself, and the shot was taken but missed | AuditAbilityTestsD.EldritchAuraBlocksMagiShotsAtStacksBesideAnyCombatMage |
| `ABILITY_AURA_OF_BRAVERY` | MATCH | 008a4b70 (flag 0x10), 00a6acd0 | flag 0x10 from the stack itself or an adjacent ally; morale = max(m, AuraOfBraveryMoraleMin = 1) and BRAVERY's max(m, 1) only without the flag — with the stock value 1 the same as the engine's two max() |  |
| `ABILITY_AURA_OF_FIRE_VULNERABILITY` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 008a4b70 (flag 0x40), 00977a80 | flags MATCH: the stack itself or any adjacent stack of either side with the aura. Multiplier: FUN_00977a80 multiplies the spell damage before protection by clamp(VulnerabilityDamageCoef, 0, 1000) (1.5) with FPU rounding, once even with several flags, for the spell's element (Fire 2 / Water 3 / Air 1 / Earth 4); the engine folds a fixed 1.5 into the protection multiplier (equal up to rounding; the spell damage path is the spells audit's) |  |
| `ABILITY_AURA_OF_ICE_VULNERABILITY` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 008a4b70 (flag 0x80), 00977a80 | as fire (Water element) |  |
| `ABILITY_AURA_OF_LIGHTNING_VULNERABILITY` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 008a4b70 (flag 0x100), 00977a80 | as fire (Air element) |  |
| `ABILITY_SLEEPING_STRIKE` | FIXED | 00a629b0, 00a5e4f0 (00a5e518 PUSH 0xa), 00a5ddb0, 00982010 | the proc (SleepingStrike_ProcFactor) is rolled first; then immune are UNDEAD (ability 0xa — the part-A row read the decompiler's decimal "10" as 0x10 IMMUNITY_TO_BLIND), MECHANICAL and ELEMENTAL, and the effect passes the spell application check (Immunity to Magic, war machines, … = ExeSpellImmune); Immunity to Blind does not protect — engine: Blind-immune and mechanical/elemental immune, undead not, checked before the roll | AuditAbilityTests.SleepingStrikeImmunityIsUndeadMechanicalElementalNotBlindImmunity |
| `ABILITY_BLINDING_ATTACK` | FIXED | 00a629b0, 00a5e440, 00a5ddb0, 00bbf000 → 00982010 / 0097c9f0 | the proc is rolled first on the strike (no melee or "living" test); the Blind then passes the spell application check, whose table gives SPELL_BLIND to the derived Immunity to Blind (undead, mechanical, elemental or Immunity to Magic in the stack's own list, HasAbilityExe) — engine: no roll against non-living targets (Vampirism included) and only the explicit IMMUNITY_TO_BLIND | AuditAbilityTestsD.BlindingAttackUsesTheDerivedBlindImmunity |
| `ABILITY_DESTRUCTION_MAGIC_MAGNETISM` | FIXED | 0085e330, called by 0085e7c0 (0085e901) and 0085edb0 (0085f041) | the area and chain resolvers first compute every victim's amount (FUN_0097d600 + Elemental Chains), then FUN_0085e330 redistributes: each victim with the ability holds share = (count / weekly growth) × MagicMagnetism_DamageRedirectPercentPerWeeklyGrowth (integer division), T = Σ shares; every other victim's amount D → max(0, trunc((float)D − (float)(D·T)·0.01f)); each magnet adds trunc((float)(share·ΣD)·0.01f) (ΣD = the others' original amounts; ×100/T when T &gt; 100) to its own amount. Nothing heals and the school is not tested — engine: Destructive area spells only, the first golem took dmg·pct through protection again and healed half | AuditAbilityTestsD.MagnetismMovesAShareOfTheOtherVictimsDamageOntoTheGolems |
| `ABILITY_ENCHANTED_OBSIDIAN` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 0097c9f0, 00982010 (009827ed), 0097f610 (0097fa9d), 0085fa00 | immunity to every non-damage spell is the spells audit's (ExeSpellImmune, MATCH); the prediction paths show 0 damage (0097fa9d) / a heal (009776e0) for the golem. The routine that turns the damage into EnchantedObsidian_DamageToHealCoef healing (RPGStats +0x2fc) was not found (no other reader of +0x2fc in the combat code) — the engine heals trunc(D × 0.5) with resurrection instead of the damage |  |
| `ABILITY_GOBLIN_THROWER` | MATCH | 008a4b70 (008a4d38–008a4dbc), 004babf0, 00a65260, 00b3bfc0 | the cyclops' throws count the creatures of the ADJACENT ALLIED stacks of the goblin family (FUN_004babf0: BaseCreature when set, else the id, == 0x75 CREATURE_GOBLIN — goblins, trappers, defilers; the sum is stored with vf 0x1a4); the engine's "CREATURE_GOBLIN*" test selects the same creatures (now a family test). Not compared: the shot itself (FUN_00b3bfc0 → FUN_00a65d50) and which goblin is spent | AuditAbilityTestsD.GoblinThrowerCountsTheGoblinFamily |
| `ABILITY_CHAIN_SHOT` | FIXED | 00a673c0 (00a6748a), 00a64ad0, 00a5dbb0, 00a59ba0, 00a5c5a0 | a shot (retaliation shots too) by a CHAIN_SHOT stack is resolved by FUN_00a64ad0 instead of the pattern: chain = main target, then up to 3 stacks each nearest (vf 0x118) to the LAST chained one among the other side's living stacks, objects and TOWN_INFERNO creatures excluded (the main target may be Inferno), ties by the battle RNG (two Range(0, n−1) draws, the second picks); ONE base roll, running value 2·roll, per target ×its range penalty (compounding) ×0.5f, then that target's damage stages — engine: own roll per target ×0.5/0.25/0.125 afterwards, ties by id, Demonic ability instead of the town, no chain at all against a Demonic main target. Kept: the engine's stack distance for vf 0x118 (metric not decoded) | AuditAbilityTestsD.ChainShotSharesOneRollHalvingDownTheChainAndSkipsInfernoCreatures |
| `ABILITY_POWER_FEED` | FIXED | 00985559, 0097c1d0, 00bc0590 | value = min(hero Knowledge, the stack's spell power) computed ONCE at the cast and stored as the hero's permanent effect 0x14d linked to the stack — the engine recomputed it from the current stack size at every spell; it still ends with the stack's death (the link's removal itself is not traced) | NewAbilityTests.PowerFeedRaisesHeroSpellPowerUpToKnowledge |
| `ABILITY_BOND_OF_LIGHT` | FIXED | 00983790 (00983ee3–00984058) | after a Light-school (FUN_00a34350 == 2) effect spell lands, every stack with BOND_OF_LIGHT (both sides) gets it too, except for Anti-Magic (0x1f) and Teleport (0x20), at mastery max(BondOfLight_MinDuplicatedEffectMastery, the cast's mastery) — engine: those two spells were copied too and the copy was capped at Expert. Not compared: the two other gates FUN_00a34670 / FUN_004e5cb0 | AuditAbilityTestsD.BondOfLightSkipsAntiMagicAndTeleportAndKeepsAHigherMastery |
| `ABILITY_DEATH_CLOUD` | FIXED | 00a64830 (special 0xa9), 00a5fde0 (00a5fe40–00a5fe72), 0097a530 case 0xa9 | the area is the 3×3 fireball area around the aimed cell (the target's exe cell), both sides, Undead skipped unless covering the aimed cell; a victim covering the aimed cell is struck ×1, every other ×0.5 (DAT_00e0ab70) — engine: within 1 of ANY cell of a large target | AuditAbilityTestsD.DeathCloudIsTheThreeByThreeAroundTheAimedCell |

## Traced but not ported (GAP)

| ID | Status | Exe | Original behaviour / note | Test |
|---|---|---|---|---|
| `ABILITY_STORMSTRIKE` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00a673c0 → 00a608d0, 00a5f620, 00a5f3b0, 00a5a440, 00a5c790 | on a strike (special 0x5b) against a target that passes the lightning immunity check FUN_00a5a440: the victims are the target plus a chain built by FUN_00a5f620 (repeated FUN_00a5f3b0 picks among the other side's stacks filtered by FUN_00a5a440), and EVERY victim takes the attacker's full computed damage FUN_00a5c790 from the strike's roll (attack/defence against that victim) — the engine chains the same damage number to adjacent enemies. FUN_00a5f3b0's pick rule and the roll argument are not decoded |  |
| `ABILITY_STORMBOLT` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00988083, 00a60b60, 00a608d0 | one charge (as the engine); the bolt is FUN_00a60b60: base roll FUN_00a597a0 then the same chain routine as Storm Strike (FUN_00a608d0, special 0x5a) — see that row |  |
| `ABILITY_SABOTAGE` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00985983 (cast case 0x14a) | no charge; the target gets effect 0x14a via vf 0x98 with duration round(FUN_00a2d700()) (one turn length) and its ATB is reset (vf 0x61(0), FUN_00a2d6a0); the engine's validity rule (mechanical / war machine with less total health) is not traced |  |
| `ABILITY_SUMMON_OTHER` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00985cf1, 00979d50 | the destination (FUN_00979d50): among the candidate cells (FUN_00b3d010 ring, FUN_00b5ff90 free) the one with the smallest FUN_00b3c6f0 distance, ties by the smallest angle to the caster→target direction (|fmod|, cells within DAT_00e21c48 kept) — the engine takes the nearest free cell; not ported (candidate set not decoded) |  |
| `ABILITY_RESURRECT_ALLIES` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00986fe0 (shared with the Resurrect spell 0xf1), 009789b0 case 0x9d | amount 100 × Archangels and the charge (> 0, spent by vf 0x34) MATCH the engine; validity is the target's vf 0x7f(1) and the resurrection itself vf 0x7e — the same path as SPELL_RESURRECT — not compared with the engine's rule (same side, not undead/mechanical/elemental, place free) |  |
| `ABILITY_RANDOM_CASTER` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00987cb1 (cast cases 0xae / 0xaf) | needs a charge (> 0, slot vf 0x2c, spent by vf 0x30); the candidate spells come from FUN_00979410 / FUN_00adfce0 / FUN_009848a0 (filtered for the target) and one is drawn with the battle RNG Range(0, n−1); not compared with the engine's list |  |
| `ABILITY_RANDOM_CASTER_BLESS` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 00987cb1 (cast case 0xaf) | as Random Caster (SPELL_ABILITY_RANDOM_CAST_DARK_LIGHT) |  |
| `ABILITY_BATTLE_DIVE` | GAP → covered by AUDIT_COMBAT.md (FIXED) | 008aaec0 (vf 0x228(0x9a) at battle start), 0097a530 | the stack is given SPELL_ABILITY_BATTLE_DIVE (0x9a) as an ability spell at battle start; 0x9a is below the FUN_00984a00 switch (spell − 0x9b) and its cast was not located; the finish strike 0x9b (×2 in FUN_00a58de0) is in part B |  |
| `ABILITY_MAGIC_ATTACK` | GAP → covered by AUDIT_COMBAT.md (FIXED; its residual note stays there) | 00a62030, 00a5c420, 00b3e8c0 → 00b3e720 | a ranged MAGIC_ATTACK strike hits the cells of FUN_00a5c420's line (FUN_00b3e8c0/00b3e720 between the two stacks' cells), both sides but only creature kinds 1/9 (and 3 when asked), not the attacker, Eldritch-flagged stacks removed (FIXED in the Eldritch row); the line algorithm FUN_00b3e720 is not decoded (the engine draws a Bresenham line between the minimum corners) |  |

## Battle-start auto placement (FUN_00578510 → FUN_0085a190)

Ported as `H5.Combat.ExeAutoPlacement` (used at battle start and by the tactics "auto place" command), replacing the
invented `BattleSetup.DefaultPlacement`. Grid: W deploy columns (2, 3 with Tactics; col 0 = own map edge) × field-height
rows; exe cell = rewrite cell + (2, 1); a stack keeps the exe max corner.

* **Dispatcher** FUN_0085a190: combat_new_autoplacing (DAT_00f43ea4, default 1) = 0, or an army with fewer than 2
  non-empty stacks (FUN_0045a320) → even spread FUN_0085a110 / FUN_00857380 (fallback column fills FUN_00859930);
  otherwise the iterative placer FUN_00859eb0.
* **Even spread** FUN_00857380: T = Σ sizes; each stack in slot order goes to the first row r (never decreasing) with
  (2r − s + 3)·T > (2·cum + s)·H where it fits; melee of an army with a hero front-first (col W−s … 0), shooters and
  hero-less armies back-first.
* **Iterative placer** FUN_00859eb0 → FUN_008598e0 → FUN_00859670, then column fills FUN_00857640 (2×2, from row 1) /
  FUN_00857780 (1×1, from row 0) for every column: big melee (category 2) to the front column on the rows with the
  longest 2-high free run in front of the zone (FUN_00857b60, rows sorted by the exe merge sort, ties right-first);
  shooters (category 4) to the back column on the K consecutive rows with the smallest free run (FUN_00857e60); goblin
  users (category 8) to the front and goblins around them (FUN_00858fb0); Aura of Magic Resistance / Shield Other
  stacks next to the shooters (FUN_008580e0, exe quirk kept: exe x,y read as grid col,row); small melee (category 3)
  to the front. Stacks are ordered by FUN_00858a80 = AI power (FUN_00bf9b80) of the stack alone against one Peasant, or
  by FUN_0085aba0 (walkers first, then the faster when a speed ≥ fieldW − W − 6, then value). When a stack is left
  over, the weakest stack is removed from the arena (FUN_00859b40) and everything is placed again; FUN_008588b0's
  retry repeats the identical placement and FUN_008599d0's join never fires (its inner loop condition is never true).
  No RNG anywhere.

| ID | Status | Exe | Original behaviour / note | Test |
|---|---|---|---|---|
| `AUTO_PLACEMENT` | FIXED | 0085a190, 0085a110, 00857380, 00859930, 00859eb0, 008598e0, 00859670, 00857640, 00857780, 00858d40, 008583c0, 00858a80, 0085a700, 0085aba0, 00857b60, 00857e60, 00858fb0, 008580e0, 00859b40 | as above — the engine spread stacks over evenly spaced preferred rows of the first two columns (invented). Not ported (GAP): the AI strategy flags of FUN_00a30730 / FUN_00a2fd40 (defensive pass FUN_008593c0, "large" and "spread" row variants FUN_00858700) — they are only computed for interactive battles with a human side, the engine always uses the AI-vs-AI defaults (all 0); the week-of-the-month stat adjustments inside the sort value (FUN_00bcdf10 / 00bcdd80 / 00bcdf30) and the speed modifier byte (FUN_00c0a2c0); object kind 4 (+2 to T, FUN_00857a30); the siege deploy width FUN_0085a2a0; FUN_0085a040 (battle start keeping already placed stacks); how a removed-but-placed record is created (the engine keeps placed ones, removed unplaced ones stay in reserve) | ExeAutoPlacementTests.SevenEqualMeleeStacksTakeTheFrontColumnInMergeSortOrder, ShootersTakeTheBackColumnAndMeleeTheFront, ASingleStackUsesTheEvenSpread, EvenSpreadWhenTheConsoleVariableIsOff, StacksThatDoNotFitAreRemovedWeakestFirst |
