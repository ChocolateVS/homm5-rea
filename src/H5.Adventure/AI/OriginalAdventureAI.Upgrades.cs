using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Combat;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.Numerics;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// The AI's choice between a creature's two upgrades (exe FUN_00cdbcc0, callers 00cdd630 purchase and 00cdeaf0 town
// upgrades) and its regrade rule (FUN_00cdc8a0, caller 00cdeaf0). Creature, skill, spell and artifact numbers are the
// exe's enum values (name tables 00acddb0, 009f4b10, 009f0df0, 009f7180).
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// What both rules look at: the counting hero (the buyer, or — a collector / supplier (hero vf 0x2bc 2 / 3) with a
    /// valid partner (vf 0x2c0) — the partner; 0x00cdbd9c..0x00cdbdf2, 0x00cdc9de..0x00cdca2e), that hero's army (the
    /// given army without a hero), its value M (004eaaa0 with hero 0) and the enemy heroes: every hero of the players
    /// 1..8 (world vf 0x68) not allied with the hero's player (00a85030) that has a position (00cd9d60: on the map,
    /// world vf 0x100, else its town, hero vf 0x54), with its army value V and the distance D = |dx| + |dy| + 50 on
    /// another floor from the counting hero's position.
    /// </summary>
    sealed class UpgradeFacts
    {
        public required Engine.Adventure G;
        public required AdventureAiStats St;
        public HeroState? H;
        public required Stack?[] Army;
        public long M;
        List<(HeroState E, long D, long V)>? _enemies;

        public long Value(Stack s) => StackValue(G, St, s, null);
        public int CountOf(int creature) => CountOf(Army, creature);
        public int CountOf(Stack?[] army, int creature)
        {
            int n = 0;
            foreach (var s in army)
                if (s is { Count: > 0 } && G.Core.Creatures.TryGetValue(s.Creature, out var c) && c.Number == creature) n += s.Count;
            return n;
        }

        Tile Where(HeroState x) =>
            x.Garrisoned && x.InTown >= 0 && G.Map.Objects.ElementAtOrDefault(x.InTown) is { } town ? town.Pos : x.Pos;

        public List<(HeroState E, long D, long V)> Enemies
        {
            get
            {
                if (_enemies != null) return _enemies;
                _enemies = new();
                if (H == null) return _enemies;
                var at = Where(H);
                foreach (var e in G.S.Heroes)
                {
                    if (!e.Alive || e.Owner < 0 || e.Owner == H.Owner || G.SameTeam(e.Owner, H.Owner)) continue;
                    var p = Where(e);
                    long d = Math.Abs(at.X - p.X) + Math.Abs(at.Y - p.Y) + (at.Floor != p.Floor ? 50 : 0);
                    _enemies.Add((e, Math.Max(1, d), ArmyValue(G, St, e.Army, null)));
                }
                return _enemies;
            }
        }

        /// <summary>00cdb570 / 00ce00c0: per enemy stack value · 10 / D, summed apart for shooters (004bb150) and the
        /// others; true when the shooters' sum is the smaller one.</summary>
        public bool MeleeOutweighsShooters()
        {
            long shoot = 0, other = 0;
            foreach (var (e, d, _) in Enemies)
                foreach (var s in e.Army.Live())
                {
                    long v = Value(s) * 10 / d;
                    if (G.Core.Creatures.TryGetValue(s.Creature, out var c) && c.IsShooter) shoot += v; else other += v;
                }
            return shoot < other;
        }

        /// <summary>00cda200 / 00cdfca0: over the enemies with D · M ≤ 20 · V the highest Light / Dark / Summoning /
        /// Destructive mastery (hero vf 0x174 of skills 0xb / 0xa / 0xc / 9); 00cdfd70 / 00cdfda0 / 00cdfdd0 = a
        /// school's share in percent of the four's sum (at least 1).</summary>
        public (int Dark, int Summoning, int Destructive, int DarkShare, int SummoningShare, int DestructiveShare) Magic()
        {
            int light = 0, dark = 0, summ = 0, destr = 0;
            foreach (var (e, d, v) in Enemies)
            {
                if (d * M > v * 20) continue;
                light = Math.Max(light, (int)e.MasteryOf("HERO_SKILL_LIGHT_MAGIC"));
                dark = Math.Max(dark, (int)e.MasteryOf("HERO_SKILL_DARK_MAGIC"));
                summ = Math.Max(summ, (int)e.MasteryOf("HERO_SKILL_SUMMONING_MAGIC"));
                destr = Math.Max(destr, (int)e.MasteryOf("HERO_SKILL_DESTRUCTIVE_MAGIC"));
            }
            int sum = Math.Max(1, light + dark + summ + destr);
            return (dark, summ, destr, dark * 100 / sum, summ * 100 / sum, destr * 100 / sum);
        }

        /// <summary>00cdb370 / 00cdfc30: the largest enemy army nearer than 20, or Σ V · 10 / D, is above M.</summary>
        public bool StrongerEnemy()
        {
            long near = 0, total = 0;
            foreach (var (_, d, v) in Enemies)
            {
                total += v * 10 / d;
                if (d < 20 && v > near) near = v;
            }
            return near > M || total > M;
        }

        /// <summary>00cda3d0 / 00cdfe30: the enemies with D · M ≤ 20 · V counted by the hero's town type (vf 0x254:
        /// 5 Academy, 6 Dungeon, 7 Necropolis, 8 Inferno); shares in percent of all of them (00cdff00 Dungeon,
        /// 00cdff20 Necropolis, 00cdff40 Inferno, 00cdff60 Academy). Null when none counts.</summary>
        public (int Academy, int Dungeon, int Necropolis, int Inferno)? Races()
        {
            int a = 0, du = 0, n = 0, inf = 0, all = 0;
            foreach (var (e, d, v) in Enemies)
            {
                if (d * M > v * 20) continue;
                switch (e.Town)
                {
                    case "TOWN_ACADEMY": a++; break;
                    case "TOWN_DUNGEON": du++; break;
                    case "TOWN_NECROMANCY": n++; break;
                    case "TOWN_INFERNO": inf++; break;
                }
                all++;
            }
            if (all <= 0) return null;
            return (a * 100 / all, du * 100 / all, n * 100 / all, inf * 100 / all);
        }

        /// <summary>00cdb760 / 00ce01a0 / 00cdff80 (threshold 4): the enemies' value-weighted mean creature tier
        /// (00cdb1d0: Σ tier · stack value / Σ stack value, creature +0x8c), weighted by V · 10 / D, is below 4
        /// (<paramref name="above"/> false) or above 4.</summary>
        public bool EnemyTier(bool above)
        {
            long a = 0, b = 0;
            foreach (var (e, d, v) in Enemies)
            {
                long tv = 0, sv = 0;
                foreach (var s in e.Army.Live())
                {
                    long x = Value(s);
                    tv += (G.Core.Creatures.TryGetValue(s.Creature, out var c) ? c.Tier : 0) * x;
                    sv += x;
                }
                long w = v * 10 / d;
                a += (sv > 0 ? (int)(tv / sv) : 0) * w;
                b += w;
            }
            return b > 0 && (above ? a / b > 4 : a / b < 4);
        }

        /// <summary>00cdb930 / 00ce0220 / 00ce0030 (threshold 7, "above"): over the enemies whose w = V · 10 / D has
        /// 3 · w &gt; 2 · M, the mean stack speed (004bc0b0) weighted by w is above 7.</summary>
        public bool FastEnemy()
        {
            long a = 0, b = 0;
            foreach (var (e, d, v) in Enemies)
            {
                long w = v * 10 / d;
                if (!(M * 2 < w * 3)) continue;
                int n = 0, sp = 0;
                foreach (var s in e.Army.Live()) { sp += StackSpeed(e, s); n++; }
                if (n <= 0) continue;
                a += sp * w / n;
                b += w;
            }
            return b > 0 && a / b > 7;
        }

        /// <summary>004bc0b0: the creature's Speed (+0x58), + 2 for a mechanical creature under March of the
        /// Machines (skill 0x7d), + 1 with skill 0x8d, + worn Boots of Swiftness (artifact 0x39) − worn Whispering
        /// Rings (0x41), not below 0. GAP-detail: the stack's own modifier (stack +0x18) and the hero's (vf 0x330
        /// +0x18) are taken as 0.</summary>
        int StackSpeed(HeroState e, Stack s)
        {
            if (!G.Core.Creatures.TryGetValue(s.Creature, out var c)) return 0;
            int v = c.Speed;
            if (e.HasPerk("HERO_SKILL_MARCH_OF_THE_MACHINES") && c.Has("ABILITY_MECHANICAL")) v += 2;
            if (e.HasPerk("HERO_SKILL_FAST_AND_FURIOUS")) v += 1;
            v += e.Artifacts.Count(x => x == "ARTIFACT_BOOTS_OF_SWIFTNESS") - e.Artifacts.Count(x => x == "ARTIFACT_WISPERING_RING");
            return Math.Max(0, v);
        }

        /// <summary>00cdbb00: no <see cref="StrongerEnemy"/>, and M is above twice the best defence of an enemy town
        /// with a Fort (town vf 0x34(1) &gt; 0): its garrison hero's army (vf 0x18(1)), else its garrison.</summary>
        public bool CanSiege()
        {
            if (H == null || StrongerEnemy()) return false;
            long best = 0;
            foreach (var t in G.S.Towns)
            {
                if (t.Owner < 0 || t.Owner == H.Owner || G.SameTeam(t.Owner, H.Owner) || t.Level("TB_FORT") <= 0) continue;
                best = Math.Max(best, ArmyValue(G, St, G.GarrisonHeroOf(t)?.Army ?? t.Garrison, null));
            }
            return M > best * 2;
        }

        /// <summary>00cdaef0(n): over the hero's slots — Zealots (0x6e) worth less than a third of the best other
        /// stack → true; else false with n &lt; 1, no Clerics (10) and fewer than two empty slots; else Clerics + n &lt; 28.</summary>
        public bool ZealotRule(int n)
        {
            long clericV = 0, zealotV = 0, best = 0;
            int clerics = 0, empty = 0;
            foreach (var s in H!.Army)
            {
                if (s is not { Count: > 0 }) { empty++; continue; }
                long v = Value(s);
                int num = G.Core.Creatures.TryGetValue(s.Creature, out var c) ? c.Number : -1;
                if (num == 10) { clericV += v; clerics += s.Count; }
                else if (num == 0x6e) zealotV += v;
                else if (best < v) best = v;
            }
            if (zealotV > 0 && zealotV * 3 < best) return true;
            if (n < 1 && clericV < 1 && empty < 2) return false;
            return clerics + n < 0x1c;
        }

        /// <summary>00cdb2d0: level (vf 0x20) ≥ 8, the enemy commanders (role 1) do not average Leadership (skill 4)
        /// 2 or more (00cda070), and Death Scream (0x3f), the spell Sorrow (0x115, vf 0xd0), a Shadow Dragon (0x2a)
        /// or a Horror Dragon (0x9e).</summary>
        public bool BansheeRule()
        {
            if (H!.Level < 8) return false;
            int sum = 0, n = 0;
            foreach (var (e, _, _) in Enemies)
                if (e.AiRole == 1) { sum += (int)e.MasteryOf("HERO_SKILL_LEADERSHIP"); n++; }
            if (n > 0 && n * 2 <= sum) return false;
            return H.HasPerk("HERO_SKILL_DEATH_SCREAM") || H.Spells.Contains("SPELL_SORROW") || CountOf(0x2a) >= 1 || CountOf(0x9e) >= 1;
        }

        /// <summary>00cd9e10: Destructive Magic ≥ 2 and Fireball (5), Firewall (0xec), Armageddon (10), Master of
        /// Fire (0x2c) or Set Afire (0xa3).</summary>
        public bool FireRule() =>
            (int)H!.MasteryOf("HERO_SKILL_DESTRUCTIVE_MAGIC") >= 2
            && (H.Spells.Contains("SPELL_FIREBALL") || H.Spells.Contains("SPELL_FIREWALL") || H.Spells.Contains("SPELL_ARMAGEDDON")
                || H.HasPerk("HERO_SKILL_MASTER_OF_FIRE") || H.HasPerk("HERO_SKILL_SET_AFIRE"));

        /// <summary>00cd9d40: the Unicorn Horn Bow (artifact 4) is worn (hero vf 0x74, 00ca6680).</summary>
        public bool Bow() => H!.Artifacts.Contains("UNICORN_HORN_BOW");

        /// <summary>00cd9de0: Treants, Treant Guardians and Anger Treants (0x35, 0x36, 0x96) in the army.</summary>
        public int Treants() => CountOf(0x35) + CountOf(0x36) + CountOf(0x96);

        /// <summary>00cdb0d0: the shooters' (ability 1 by 00b61ba0: Shots &gt; 0) share of the army's value in percent.</summary>
        public long ShooterShare()
        {
            long sh = 0, all = 0;
            foreach (var s in Army.Live())
            {
                long v = Value(s);
                if (G.Core.Creatures.TryGetValue(s.Creature, out var c) && c.IsShooter) sh += v;
                all += v;
            }
            return all > 0 ? sh * 100 / all : 0;
        }

        /// <summary>00cdb040: the casters' share of the army's stacks in percent (ability 0x45 by 00b61ba0: listed,
        /// or a known spell passing 00a349f0 — taken as any known spell).</summary>
        public int CasterShare()
        {
            int n = 0, all = 0;
            foreach (var s in Army.Live())
            {
                if (G.Core.Creatures.TryGetValue(s.Creature, out var c) && (c.Has("ABILITY_CASTER") || c.KnownSpells.Count > 0)) n++;
                all++;
            }
            return all > 0 ? n * 100 / all : 0;
        }

        public int Destructive => (int)H!.MasteryOf("HERO_SKILL_DESTRUCTIVE_MAGIC");
    }

    static UpgradeFacts FactsFor(Engine.Adventure g, AdventureAiStats st, HeroState? hero, Stack?[] army)
    {
        if (hero != null)
        {
            if (RoleOf(hero) is HeroRole.Collector or HeroRole.Supplier && hero.AiPartner >= 0
                && g.S.Hero(hero.AiPartner) is { Alive: true } partner)
                hero = partner;
            army = hero.Army;
        }
        return new UpgradeFacts { G = g, St = st, H = hero, Army = army, M = ArmyValue(g, st, army, null) };
    }

    /// <summary>
    /// FUN_00cdbcc0: which of a base creature's two upgrades (1 / 2) to take. Counts c1 / c2 of the two upgrades in the
    /// counting army (<see cref="UpgradeFacts"/>): Bone Dragon / Genie (0x29 / 0x41) with c1 &lt; c2 → 1; c1 &gt; 0 and
    /// c2 ≤ c1 / 2 → 1; c2 &gt; 0 and c1 ≤ c2 / 2 → 2; then the base creature's case; the cases that do not decide
    /// and every other creature draw rand(0..99) / 50 + 1 (world generator, 008e7840) — ours from a stream seeded by
    /// the game seed, day, player, counting hero and creature, so the trial purchase and the real one agree.
    /// </summary>
    public static int UpgradeChoice(Engine.Adventure g, AdventureAiStats st, HeroState? hero, Stack?[] army, string baseCreature)
    {
        if (!g.Core.Creatures.TryGetValue(baseCreature, out var bd) || bd.Upgrades.Count < 2) return 1;
        var f = FactsFor(g, st, hero, army);
        int Num(string id) => g.Core.Creatures.TryGetValue(id, out var d) ? d.Number : -1;
        int c1 = f.CountOf(Num(bd.Upgrades[0])), c2 = f.CountOf(Num(bd.Upgrades[1]));
        if (bd.Number is 0x29 or 0x41 && c1 < c2) return 1;
        if (c1 > 0 && c2 <= c1 / 2) return 1;
        if (c2 > 0 && c1 <= c2 / 2) return 2;
        bool h = f.H != null;
        switch (bd.Number)
        {
            case 3:    // Archer
                if (!h || f.Bow()) return 1;
                if (f.MeleeOutweighsShooters()) return 2;
                return f.CanSiege() ? 2 : 1;
            case 5:    // Footman
                return h && f.MeleeOutweighsShooters() ? 1 : 2;
            case 9:    // Priest
                return h && f.ZealotRule(0) ? 1 : 2;
            case 0xb:  // Cavalier
            {
                if (!h) return 2;
                var m = f.Magic();
                if (m.Dark > 1 && m.DarkShare >= 50) return 1;
                int paladins = f.CountOf(0xc);
                if (paladins > 0) return paladins > 3 ? 2 : 1;
                return Array.FindIndex(f.Army, s => s is not { Count: > 0 }) == -1 ? 2 : 1;
            }
            case 0xd:  // Angel
                if (!h || f.CountOf(0xe) < 2) return 1;
                return f.StrongerEnemy() ? 2 : 1;
            case 0xf:  // Familiar
                if (h && f.Races() is { } r0 && r0.Dungeon + r0.Necropolis >= 50) return 1;
                return f.CasterShare() > 0x20 ? 2 : 1;
            case 0x11: // Demon
                return h && f.StrongerEnemy() ? 1 : 2;
            case 0x15: // Succubus
                if (h && f.Races() is { } r1)
                {
                    if (r1.Inferno >= 50) return 2;
                    if (r1.Academy + r1.Necropolis >= 50) return 1;
                }
                break;
            case 0x19: // Pit Fiend
                return h && f.EnemyTier(above: false) ? 2 : 1;
            case 0x1d: // Skeleton
            case 0x21: // Manes
                if (h && f.MeleeOutweighsShooters()) return 2;
                break;
            case 0x23: // Vampire
                if (h && f.Races() is { } r2 && r2.Academy + r2.Necropolis >= 50) return 1;
                break;
            case 0x27: // Wight
                if (h && f.BansheeRule()) return 2;
                break;
            case 0x2b: // Pixie
                return f.Treants() > 1 ? 2 : 1;
            case 0x2f: // Wood Elf
                if (!h) break;
                if (f.Bow()) return 1;
                if (f.MeleeOutweighsShooters() || f.EnemyTier(above: true)) return 2;
                break;
            case 0x31: // Druid
                if (h && f.Destructive > 1) return 2;
                break;
            case 0x33: // Unicorn
            {
                if (h)
                {
                    var m = f.Magic();
                    if ((m.Destructive > 1 && m.DestructiveShare >= 50) || (m.Dark > 1 && m.DarkShare >= 50)) return 1;
                }
                return 2;
            }
            case 0x35: // Treant
                if (h && f.ShooterShare() >= 50) return 1;
                break;
            case 0x37: // Green Dragon
                if (h && f.Races() is { } r3 && r3.Dungeon >= 50) return 1;
                break;
            case 0x39: // Gremlin
                if (!h || !f.CanSiege() || c2 > 9) return 1;
                return 2;
            case 0x3b: // Stone Gargoyle
                if (!h) return 1;
                if (f.H!.Class == "HERO_CLASS_WARLOCK") return 2;
                return f.Destructive < 2 ? 1 : 2;
            case 0x3d: // Iron Golem
            {
                if (!h) break;
                var m = f.Magic();
                if (m.Destructive > 1 && m.DestructiveShare >= 50) return 2;
                break;
            }
            case 0x3f: // Mage
                return f.CountOf(0x40) > 0x13 ? 2 : 1;
            case 0x45: // Giant
                return h && f.MeleeOutweighsShooters() ? 2 : 1;
            case 0x49: // Blood Maiden
            {
                if (!h) break;
                var m = f.Magic();
                if (m.Dark > 1 && m.DarkShare >= 50) return 2;
                break;
            }
            case 0x4b: // Minotaur
                if (h && f.Races() is { } r4 && r4.Necropolis >= 50) return 1;
                break;
            case 0x53: // Deep Dragon
            {
                if (!h) break;
                var m = f.Magic();
                if ((m.Destructive > 1 && m.DestructiveShare >= 50) || (m.Summoning > 1 && m.SummoningShare >= 50)) return 1;
                break;
            }
            case 0x5c: // Defender
                if (!h) break;
                if (f.FastEnemy()) return 1;
                if (f.ShooterShare() >= 50) return 2;
                break;
            case 100:  // Rune Mage
                if (h && f.MeleeOutweighsShooters()) return 1;
                break;
            case 0x66: // Thane
                if (h && f.FireRule()) return 1;
                break;
            case 0x75: // Goblin
                if (h && f.Races() is { } r5 && r5.Academy + r5.Dungeon + r5.Necropolis >= 50) return 2;
                break;
            case 0x7d: // Orc chief (Butcher)
                if (f.CountOf(0xb1) > 0x3b) return 1;
                break;
        }
        var rng = new Rng(Mix(g.S.Rng.S0, (ulong)g.S.Day, (ulong)(g.Current.Index + 1), (ulong)((f.H?.Id ?? -1) + 1), (ulong)bd.Number, 0x0CDBCC0));
        return rng.Range(0, 99) / 50 + 1;
    }

    /// <summary>
    /// FUN_00cdc8a0: whether a stack of a creature with a base (004babd0: creature +0x100, BaseCreature) is regraded to its base's other upgrade.
    /// The regrade's cost (004bbce0 for the other variant) must be payable (009d0720); then the stack creature's case
    /// over the same facts as <see cref="UpgradeChoice"/> (n = the stack's count); every other creature: no.
    /// GAP-detail: the cost test is taken over the whole stack (the argument of 009d0f60 is not decoded).
    /// </summary>
    public static bool RegradeWanted(Engine.Adventure g, AdventureAiStats st, HeroState? hero, Stack?[] army, Stack stack)
    {
        if (!g.Core.Creatures.TryGetValue(stack.Creature, out var cd) || !g.IsUpgradedCreature(cd)) return false;
        var bd = g.Core.Creatures.GetValueOrDefault(cd.BaseCreature) ?? g.Core.Creatures.Values.FirstOrDefault(b => b.Upgrades.Contains(stack.Creature));
        if (bd == null || bd.Upgrades.Count < 2) return false;
        int other = bd.Upgrades[0] == stack.Creature ? 2 : 1;
        var (target, cost) = g.UpgradeQuote(stack.Creature, other, stack.Count, false);
        if (target == null || !(Affordable(g.Current.Purse, new Purse(cost)) >= 1.0f)) return false;
        var f = FactsFor(g, st, hero, army);
        bool h = f.H != null;
        int n = stack.Count;
        switch (cd.Number)
        {
            case 0x1a: return h && f.EnemyTier(above: false);                              // Balor
            case 0x1e: return h && f.MeleeOutweighsShooters();                             // Skeleton Archer
            case 0x28: return h && f.BansheeRule();                                        // Wraith
            case 0x2c: return f.Treants() > 1;                                             // Sprite
            case 0x32: return h && f.Destructive > 1;                                      // Druid Elder
            case 0x3a: return h && f.CountOf(0x9f) < 10 && n < 0x14;                       // Master Gremlin
            case 0x3e:                                                                     // Steel Golem
            {
                if (!h) return false;
                var m = f.Magic();
                return m.Destructive > 1 && m.DestructiveShare >= 50;
            }
            case 0x40: return h && n > 0x1d;                                               // Archmage
            case 0x46:                                                                     // Titan
            case 0xaa: return h && f.MeleeOutweighsShooters();                             // Flame Keeper
            case 0x6b:                                                                     // Longbowman
            case 0x93: return h && f.Bow();                                                // Sharpshooter
            case 0x6e: return h && f.ZealotRule(n);                                        // Zealot
            case 0x6f: return h && f.CountOf(f.H!.Army, 0xc) < 4 && n < 5;                 // Champion
            case 0x76: return h && f.Races() is { } r0 && r0.Academy + r0.Dungeon + r0.Necropolis >= 50;   // Goblin Trapper
            case 0x83: return h && f.Races() is { } r1 && r1.Dungeon + r1.Necropolis > 0x4a;               // Quasit
            case 0x91: return f.Treants() < 2;                                             // Dryad
            case 0x96: return h && f.ShooterShare() >= 50;                                 // Anger Treant
            case 0x98: return h && !f.MeleeOutweighsShooters();                            // Skeleton Warrior
            case 0x9b: return h && f.Races() is { } r2 && r2.Academy + r2.Necropolis >= 50;                // Nosferatu
            case 0x9d: return h && !f.BansheeRule();                                       // Banshee
            case 0xa0: return h && f.H!.Class != "HERO_CLASS_WARLOCK" && f.Destructive < 2;                // Marble Gargoyle
            case 0xab: return h && f.FireRule();                                           // Thunder Thane
            case 0xb1: return f.CountOf(0xb1) - n > 0x3c;                                  // Orc Chieftain
        }
        return false;
    }
}
