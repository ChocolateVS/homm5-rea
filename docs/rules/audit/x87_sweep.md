# x87 sweep — rules float arithmetic outside the damage pipeline

H5_Game.exe runs every float operation under `_control87(0xa031f)` (24-bit mantissa, round toward zero; see combat_x87.md
for the evidence). This ledger lists the rules sites outside the damage pipeline of combat_x87.md / adventure_x87.md that
compute in C# double / float, with the exe function each ports and its status:

- FIXED: disassembly read, now `H5.Core.Numerics.X87` steps in the exe's order (every FSTP float / chained FPU op chopped,
  FISTP truncating).
- MATCH: a single int × float product truncated once (or integer-only arithmetic): the double port gives the same integer.
- OPEN: not yet traced or not yet converted (each needs its exe site read first; not changed on a guess).

Tests: tests/H5.Combat.Tests/X87SweepTests.cs. Data reads: every game-data float / int goes through X87.ParseFloat /
X87.ParseInt (XmlFloatScanTests, XmlIntScanTests).

## Converted

| Site | Status | Exe | Original behaviour | Ours before | Test |
|---|---|---|---|---|---|
| Poisoner chance (`Battle.PoisonerChance`, Battle.Specials.cs) | FIXED | 009844e0 | FILD level · PerLevel (+0x8fc) + PlagueProb (+0x8f8), FSTP float, min 1 (00465610), max 0 (00465640), FMUL 100.0f (00e182c0), FISTP chop | double sum: level 1 → 12 % (exe 11), level 3 → 16 (exe 15) | SpecialistChanceChopsEachStep |
| Sacred Hammer chance (`SacredHammerChance`) | FIXED | 00bbebd0 (00bbec3b..00bbec86) | same chain on +0x938 / +0x934, explicit chop control word | levels 1–4 one point high (23 / 26 / 29 / 32, exe 22 / 25 / 28 / 31) | SpecialistChanceChopsEachStep |
| Hero strike kills (`HeroKills`, `HeroStrikeDamage`) | FIXED | 00bc1a50 (00bc1b09..00bc1b64) | chop(chop(chop(chop(l30 − l1) · (level − 1)) · 0.033333335f (00e84984)) + l1), FIMUL health, FISTP chop | double ÷ 30: level 2 vs 30 HP tier 1 → 70 (exe 69); 104 of 960 sampled (tier, level, HP) cases differed | HeroStrikeKillsChopTheThirtiethStep |
| Offender hero strike bonus | FIXED | 00bc1b90 (00bc1d5a..00bc1d7f) | trunc(chop(chop(chop(level · +0x10) + 1.0f) · damage)) | C# float (round to nearest) | LevelBonusFactorTruncatesTheChoppedProduct |
| Cavalry Commander holy charge (`HolyChargeDamage`, Battle.Sweep5.cs) | FIXED | 00bc1b90 (00bc1e14..00bc1e3b) | trunc(chop(chop(chop(clamp(p) · level) + 1.0f) · damage)) | double | (same chain) |
| Death Wail damage | FIXED | 0085e610 | trunc(chop(chop(count · (Const (int +0x280) − morale)) · Coef (+0x278))), then trunc(chop(that / 00497b50(Argument, gap − 1))) | C# float product (nearest), double division by DetMath.Pow | |
| Defend / Take Roots defence bonus (`DefendPostureBonus`) | FIXED | 008a22f0 | x = chop(FILD defence · +0x538 / +0x2c0), Hold Ground chop(x · +0x55c / +0x560), FISTP chop(0.001f (00e155ac) + x), at least 1 | double; no shipped value differs (the 0.001 absorbs the error) | |
| Combat Power Bargain cost (Battle.Sweep17.cs) | FIXED | 00a34886, 00a3498f..00a349c4 | chop(chop(1 − r) − chop(level · per)), clamp [0.5, 1], FIMUL cost, truncated; Arcane Training min(chop(c · 0.8f), chop(c − 1)) — as the adventure copy (Adventure.Spells.cs) | double | |
| Call of the Wasp damage | FIXED | 00976db0 (spell 0x27, spec 0x1a) | trunc(chop(chop(chop(level · +0x850) + 1.0f) · damage)) | double | |
| Disrupter damage (Disrupting Ray) | FIXED | 00976db0 (spell 0xd, spec 0x2a) | trunc(chop(chop(chop((level − 1) · +0x8a0) / FILD trunc(+0x89c)) + +0x898) + damage) | double | |
| Knight Training quote (Adventure.TownSpecials.cs) | FIXED | 00cd3a73..00cd3aa0 | factor = chop(chop(FILD (100 − discount) · BaseCostMultiplier) · 0.01f (00e15a80)), max 0, scale = chop(FILD count · factor) | double products rounded to nearest float | |

## Open (from the 2026-12-16 inventory; not converted)

| Site | Exe | Note |
|---|---|---|
| `DamageRangeOf` (Bless / Curse / Berserk / Fog Veil, Battle.Stats.cs) | 008a2630 | the exe's order differs from ours (Curse checked before Bless, Berserk factor max(1 + v, 00e0be10), rage bonus added last); needs a full disassembly read |
| `InitiativeOf` / `EffectInitiativeFactors` | 008a4330, 004e4270, 008a4619..008a4647 | double product chain |
| `SpeedOf` (Wound), `FormationBonus`, magic proof / vulnerability | 004bc0b0, 0097b009, 00977c1c | |
| Divine Vengeance ×sqrt(frags) | not located (AUDIT_COMBAT.md) | |
| `ProcChance`, Explosion, Gating portion, damage share split | none cited | exe site unknown |
| Syphon mana, Scavenger, Bear Roar chance, Furious / Dragon Talon initiative, Empathy ATB, summoned HP, Dark Renewal / Magi ATB, Summon Hive, Defile mana, Elemental chain, Banish, DispelPercent | 0097bd60, 0098624f, 00a5e800, 00a75930, 00a6cd80, 004bcd71, 00978670, 00bbf610, 008b1090, 008a11c0, 0097d600, 00984a00, 00bbe8b0 | double / C# float chains |
| Siege tower damage, Melt Artifact heal | 00bfdfb0 → 00bcdf10 | |
| ATB time / AddAtb | 00a6a060, 00a2d6c0, 00a6e440, 004e4920 | combat_x87.md: tick already single precision; the (1 − atb) · full products are not |
| `SetHeroesExpCoef` (AdvApi.Heroes.cs) | 005e2c70 → 004c2820 | C# float (nearest) · 100 + 0.5; the float steps are not in 005e2c70 itself |
| `TriggerNumber` (AdvApi.Core.cs), `TileCoord` (MapLoader.cs) | 004c0d00, 0041d360 / 0041cfe0 | ported as round-to-nearest-even; a plain FISTP under the game's control word truncates unless that code runs under another control word — to be checked before changing (TileCoord moves map objects) |
| Hall of Fame score | 0068d3e0 | C# float chain |
| Adventure AI valuations (OriginalAdventureAI.*: ResourceValue, HeroEstimate, TownValue, HireValue, Affordable, PositionValue, RandomizedValue, BattleEstimate, BuildingValue, Hire / Caravans / Build / Search / Threats) | 004ea050, 004eb050, 004eb480, 004ea3b0, 009d0500, 00872220, 00a78940, 00bc3af0, 00b01af0, 008683f0, 00866a50, 009c3a60, 00a79700 | double; decide AI moves |
| Combat AI (AI/CombatValue.cs ≈30 sites, OriginalBattleAI*.cs incl. the retreat ratio 00c97599) | 00bf9b80, 00bf9cc0, 00bf9d30, 00bfa610, 00bfb3d0, 00bfb880, 00a2f280, 0085be20, 00bf9f80 | double; the retreat ratio decides retreats |

Single products truncated once (probably MATCH by the rule above; read from the source only, exe not yet checked): Battle.Spells.cs 253, 254, 261, 303, 490, 1063, 1362; Battle.Abilities.cs
491, 492, 501, 653; Battle.RuneAudit.cs 76–79; Battle.Sweep11.cs 20; Battle.Sweep3.cs 43; Battle.Sweep18.cs 174;
Battle.AbilitiesD.cs 221; Adventure.Turns.cs MaxMana (00b50470); Adventure.Altar.cs (00b00e30); elemental artifacts ×1.5 (00976db0).
