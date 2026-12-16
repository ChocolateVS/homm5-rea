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
| AI retreat threshold and ratio (`OriginalBattleAI.RetreatThreshold`, `RetreatDecisionSteps`) | FIXED | 00c972d0 (0x00c975e1..0x00c97646, 0x00c976b0..0x00c976c4) | FSUBR t − offset (004f6680), FSTP; FILD experience · 5e-6f, capped at 0.3f, FADD t, FSTP; attacker FSUB 0.06f, FSTP; ratio FILD own / (FILD enemy · 1.1f FIADD own), FCOMP t — every step chopped | C# float subtraction (nearest), double experience term and ratio | Threshold_follows_the_artifact_steps_difficulty_experience_and_attacker, A_hopeless_valuable_hero_retreats_on_hard_but_not_on_normal |
| Hero strike kills (`HeroKills`, `HeroStrikeDamage`) | FIXED | 00bc1a50 (00bc1b09..00bc1b64) | chop(chop(chop(chop(l30 − l1) · (level − 1)) · 0.033333335f (00e84984)) + l1), FIMUL health, FISTP chop | double ÷ 30: level 2 vs 30 HP tier 1 → 70 (exe 69); 104 of 960 sampled (tier, level, HP) cases differed | HeroStrikeKillsChopTheThirtiethStep |
| Offender hero strike bonus | FIXED | 00bc1b90 (00bc1d5a..00bc1d7f) | trunc(chop(chop(chop(level · +0x10) + 1.0f) · damage)) | C# float (round to nearest) | LevelBonusFactorTruncatesTheChoppedProduct |
| Cavalry Commander holy charge (`HolyChargeDamage`, Battle.Sweep5.cs) | FIXED | 00bc1b90 (00bc1e14..00bc1e3b) | trunc(chop(chop(chop(clamp(p) · level) + 1.0f) · damage)) | double | (same chain) |
| Death Wail damage | FIXED | 0085e610 | trunc(chop(chop(count · (Const (int +0x280) − morale)) · Coef (+0x278))), then trunc(chop(that / 00497b50(Argument, gap − 1))) | C# float product (nearest), double division by DetMath.Pow | |
| Defend / Take Roots defence bonus (`DefendPostureBonus`) | FIXED | 008a22f0 | x = chop(FILD defence · +0x538 / +0x2c0), Hold Ground chop(x · +0x55c / +0x560), FISTP chop(0.001f (00e155ac) + x), at least 1 | double; no shipped value differs (the 0.001 absorbs the error) | |
| Combat Power Bargain cost (Battle.Sweep17.cs) | FIXED | 00a34886, 00a3498f..00a349c4 | chop(chop(1 − r) − chop(level · per)), clamp [0.5, 1], FIMUL cost, truncated; Arcane Training min(chop(c · 0.8f), chop(c − 1)) — as the adventure copy (Adventure.Spells.cs) | double | |
| Call of the Wasp damage | FIXED | 00976db0 (spell 0x27, spec 0x1a) | trunc(chop(chop(chop(level · +0x850) + 1.0f) · damage)) | double | |
| Disrupter damage (Disrupting Ray) | FIXED | 00976db0 (spell 0xd, spec 0x2a) | trunc(chop(chop(chop((level − 1) · +0x8a0) / FILD trunc(+0x89c)) + +0x898) + damage) | double | |
| Knight Training quote (Adventure.TownSpecials.cs) | FIXED | 00cd3a73..00cd3aa0 | factor = chop(chop(FILD (100 − discount) · BaseCostMultiplier) · 0.01f (00e15a80)), max 0, scale = chop(FILD count · factor) | double products rounded to nearest float | |
| AI resource value (`ResourceValue`, OriginalAdventureAI.Values.cs) | FIXED | 004ea050 (0x004ea074..0x004ea14b) | gold first, then wood … gems: acc = ftol(chop(chop(w(i) · FIMUL amount) + FILD qword acc)) | double product + sum | (determinism goldens) |
| AI hero estimate (`HeroEstimate`) | FIXED | 004eb050 (0x004eb1e4..0x004eb2b8) | mp = ftol(chop(FILD moves → FSTP float · float coef)); armyF = chop(FILD qword army + 1.0); f = chop(chop(FILD qword sum + 100000.0) · 1e-5) (doubles 00e185a8 / 00e185a0), commander chop(f + f); ftol(chop(FILD ValueOfHero + chop(f · armyF))) | double chain | (determinism goldens) |
| AI town value growth part (`TownValue` → `GrowthValue`) | FIXED | 004eb480 (0x004eb5d7..0x004eb5f7) | ftol(chop(chop(FILD qword gw · chop(1.0 / FILD (15 − 2 · day))) + 0)) | double: gw = 13 on day 1 → 1 (exe 0); every gw that is a multiple of 15 − 2 · day was one high | AiX87Tests.Growth_value_chops_the_reciprocal_of_the_days_left |
| AI hire value of a town's offers (`HireValue`) | FIXED | 004ea3b0 (0x004ea434..0x004ea4d9) | f = 0.1 / 0.25 (doubles 00e18598 / 00e18590); acc = ftol(chop(chop(FILD qword (n · power) · f) + FILD qword acc)) | double | (determinism goldens) |
| AI affordable ratio (`Affordable`, Caravans `Ratio`) | FIXED | 009d0500 (0x009d0514..0x009d051a) | per costed resource chop(FILD have / FIDIV need), negative → 0, min, start 1e30f (00e651e4) | C# float division (nearest); start float.MaxValue (same outcome: both ≥ int.MaxValue) | |
| AI position value (`PositionValue`) | FIXED | 00872220 (0x008722d4..0x0087230e) | ftol(chop(chop(FILD qword P · float c) − chop(FILD qword Q · float c))) | double | |
| AI old-target bonus (`OldTargetValue`) | FIXED | 00a78940 (0x00a78a74..0x00a78a96) | v ≥ 0: ftol(chop(FILD qword v · float m)); v < 0: ftol(chop(chop(FILD qword v → FSTP float) / float m)) | C# (float)v (nearest) and double: −16777219 → −16777220 (exe −16777218) | AiX87Tests.Old_target_value_chops_a_negative_value_to_float |
| AI random factor (`RandomizedValue`) | FIXED | 00a78940 (0x00a78af5..0x00a78b1a) | v > 0: max(1, ftol(chop(chop(FILD r · FILD qword v) · 0.01f))) (00e15a80); else ftol(chop(chop(FILD qword v / FIDIV r) · 100.0f)) (00e182c0) | double: r = 59, v = 611178003 → 360595013 (exe 360594976) | AiX87Tests.Randomized_value_chops_the_product_before_the_hundredth |
| AI battle estimate value (`BattleEstimate`, Fight.cs) | FIXED | 00bc3af0 (0x00bc3d73..0x00bc3d81, 0x00bc3e49..0x00bc3eca) | A, E, G (00bc3700: FILD qword of the 64-bit difference), the army sums (004ea9d0 int64, 00bc3a40 max of them) exact; defender hero ftol(chop(FILD qword est / n + chop(G · c))); rival armies ft = chop(f · total), ftol(chop(chop(chop(chop(ft − m) · 0.1) + G) · c)); else ftol(chop(G · c)) | double | (determinism goldens) |
| AI hire score (`HireScore`, Hire.cs) | FIXED | 0086aa50 (0x0086ab1e..0x0086ab2c, 0x0086ad98..0x0086add3) | hv = chop(FILD qword value · coef); s = chop(chop(f · hv) / chop(FILD qword resource value + 1.0)) | double | |
| AI race coefficients (`RaceCoefficients`, `Normalise`) | FIXED | 008683f0 (0x008684f5..0x0086851b), 008669d0 (0x00866a2e..0x00866a38), 00867080 (0x0086711e..0x00867124), 00867150 (0x0086720a), 00866a50 (0x00866b22..0x00866b35) | P += chop(FILD qword (power · count)) for armies / garrisons, P += chop(chop(… · factor)) for the stock (0.1) and growth (1.0); H += 1.0; k = chop(1.0 / max); v = chop(k · v); coef = chop(P / H) or chop(P + 1.0) | double | |
| AI caravan score (`CaravanPurchases`) | FIXED | 0086a350 (0x0086a641..0x0086a64d) | chop(chop(FILD qword (power · count) · factor) / FIDIV days) | double | |
| AI build weight (`BuildWeight`) | FIXED | 009c3a60 (0x009c3ac8..0x009c3ad6) | main town chop(FILD days · level · 2.7) (double 00e64030) | double: 10 · 2.7 = 27.000000000000004 > 27 (exe 27.0f, a tie with an unscaled 27 → the merge sort's tie rule) | |
| AI value gains V1 − V0 (dwelling for the hero, Blacksmith machines, artifact purchase, meeting artifact moves, supplier merge, creature transformer) | FIXED | 009c41c0 0x009c4563, 00cddaf0 0x00cddce0, 00bc45a0 0x00bc4705, 00bc4790 0x00bc49dc, 00cde140 0x00cde2e4, 00cdef70 0x00cdf0f8 (the forge 00bc4e80 0x00bc514e and the grail value 00bc7340 0x00bc75ab were already chopped) | V0 = FILD qword → double (exact); d = chop(FILD qword V1 − V0), compared with the best (strict) | exact double difference (gains beyond 24 bits no longer tie) | |
| AI greedy purchase Δ (`Purchase`, Recruit.cs) | FIXED | 00cde4c0 (0x00cde992..0x00cde9a0) | chop(chop(chop(V1 − V0) + FILD qword M1) − M0) | double | |
| AI supplier test ratio (`SupplierTest`) | FIXED | 00c5af30 (0x00c5b016..0x00c5b04d) | chop(FILD qword after / before) > 1.1 (double 00e72bf8) | double quotient | |
| AI map building values (`BuildingValue`, `TreeValue`, `TreasureValue`, Providers.cs) | FIXED | 00b01af0 (0x00b01c8b..0x00b01f70, 0x00b02334..0x00b02385), 00a832b0 (0x00a83630..0x00a8363e) | water wheel ftol(chop(w · FILD n)); windmill / lean-to ftol(chop(chop(avg · 9 / 5) · 0.5)); wagon ftol(chop(chop(FILD minor · 50 + chop(chop(chop(avg · 7) · 0.5) · 40)) · 0.01)); garden ftol(chop(chop(chop(w5 · 5) + chop(w6 · 500)) · 0.5)); tree FISTP chop(w6 · 2000), chop(w5 · 10); treasure ftol(chop(FILD extra + max(v, e))) | double (no value of a stock weight below 2^24 differs except through ties) | |
| AI threat (`CheckThreats`, `ThreatTable.Add`, Threats.cs) | FIXED | 0086cd10 (0x0086d29e..0x0086d3ac), 00c28bf8..0x00c28c14 | calming FISTP chop(chop(FILD acc → FSTP float) / float divisor); eff = FISTP chop(chop(cost → float) − chop(FILD acc · float coef)); threat = chop(chop(value · multiplier) / max(1e-4, chop(FILD eff / FIDIV MP))); per-hero and per-town sums chopped | C# float (nearest) and double | |
| AI town protection / interception (`Protect`, Search.cs) | FIXED | 00a78b60 (0x00a79308..0x00a7932a, 0x00a794cd, 0x00a796c0..0x00a796cc) | ftol(chop(chop(chop(FILD days · threat) / FILD (days² + 1)) + FILD qword value)); chop(threat + total); ftol(chop(chop(FILD qword estimate + threat) + FILD qword value)) | double | |
| AI strategic damping (`DampedValue`, Search.cs) | FIXED | 00a79700 (0x00a79a5d..0x00a79a9e) | ftol(chop(chop(t3 / chop(chop(t3 + u) − limit)) · FILD qword v)), t3 = chop(FILD T · 3.0), u = FILD cost (+ 2^32 chopped when negative) | double | |
| AI grail guess and destination (Grail.cs) | FIXED | 00bc6530 (0x00bc6690..0x00bc66c4, 0x00bc6737..0x00bc674f, 0x00bc7305), 00a7ae20 (0x00a7af24..0x00a7af33) | template row / col floor(chop(chop(chop(FILD d · 5.0f) · 1/12f or 0.0625f) + 0.5)); probability chop(FILD n / FIDIV met); destination ftol(chop(value · probability)) | C# float (nearest), double | |
| AI market exchange score (Market.cs) | FIXED | 008e70d0 (0x008e735f..0x008e736b) | chop(chop(w · FIMUL surplus) · 0.5) | double | |
| AI hero level factor (`HeroLevelFactor`) | MATCH | 004ea520 (0x004ea574..0x004ea598), 004ea220 (0x004ea261..0x004ea26e) | ftol(chop(chop(FILD level · float coef) + 1.0)) | double; chop never crosses an integer below 2^24, so trunc is the same | |
| AI experience gain (`ExpGain`), Supplier lowest slot / offload sign, grail minimum, creature value ftol(max(Power, 1) · 100) | MATCH | 00bc3700 (0x00bc3732), 00cdab70 (0x00cdac8a), 00cdd102, 00bc73bb, 004e9b30 / 0x004ea48a / 0x004eb51b | FILD qword of an int64 difference (exact); exact compares; only the sign of a chopped difference used; FILD int; one int × 100.0 product truncated | exact / same | |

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
| Combat AI (AI/CombatValue.cs ≈30 sites, OriginalBattleAI*.cs; the retreat ratio is converted, row above) | 00bf9b80, 00bf9cc0, 00bf9d30, 00bfa610, 00bfb3d0, 00bfb880, 00a2f280, 0085be20, 00bf9f80 | double; the retreat ratio decides retreats |
| AI strategic capture bonus (Search.cs `StrategicPropagation`) | 00a79700 (0x00a799e8..0x00a799fb) | ftol(chop(chop(FILD a / FIDIV n) + 1.0) · FILD qword v) read; the bonus itself is a GAP (ownable vf 0x38 / 0x3c unidentified), not ported |
| AI default average resource value (`DefaultAverage`, Money.cs) | CPlayerAIInformation constructor (not located) | (1 + … + 1) / 7 kept as a double; the constructor's value and its precision are not traced |
| AI monster join decision compare with 100.0 (was listed as the transformer tail) | 00cdf1b0 (0x00cdf391..0x00cdf3a8, 0x00cdf4a4..0x00cdf4b8; the address range is past 00cdef70's end) | chop(FILD qword V1 − double V0) stored, compared with 100.0 (00e0d608): > 100.0 keeps the join; ported in `OriginalAdventureAI.AnswerJoin` as X87.AddExact(V1, −V0) > 100.0 (AUDIT_AI "Monster join offer") |

Single products truncated once (probably MATCH by the rule above; read from the source only, exe not yet checked): Battle.Spells.cs 253, 254, 261, 303, 490, 1063, 1362; Battle.Abilities.cs
491, 492, 501, 653; Battle.RuneAudit.cs 76–79; Battle.Sweep11.cs 20; Battle.Sweep3.cs 43; Battle.Sweep18.cs 174;
Battle.AbilitiesD.cs 221; Adventure.Turns.cs MaxMana (00b50470); Adventure.Altar.cs (00b00e30); elemental artifacts ×1.5 (00976db0).
