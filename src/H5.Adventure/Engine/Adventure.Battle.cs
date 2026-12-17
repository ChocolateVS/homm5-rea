using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using HeroState = H5.Adventure.State.HeroState;
using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Adventure.Engine;

// Encounters, combat hand-off to H5.Combat, and applying battle results.
public sealed partial class Adventure
{
    // ------------------------------------------------------------------ army power

    // Army power: Adventure.ArmyPower.cs (exe 004e9b90 / 004eaaa0 / 004eabb0).

    // GetHeroStat morale / luck: vf 0x140 = 00b4cb60 / vf 0x13c = 00b4cb40 clamp vf 0xc / vf 8 (HeroMoraleStat /
    // HeroLuckStat: Pariah, the grail luck terms) to [-5, 5]. Where the exe keeps the until-next-battle bonuses (Buoy,
    // Faerie Ring, Fountain of Youth …) is not traced; ours adds them on top as before.
    int HeroMorale(HeroState h) => HeroMoraleStat(h) + h.NextBattleMorale;

    int HeroLuck(HeroState h) => HeroLuckStat(h) + h.NextBattleLuck;

    // ------------------------------------------------------------------ neutral encounters

    static int MoodIndex(string mood) => mood switch
    {
        "MONSTER_MOOD_FRIENDLY" => 0, "MONSTER_MOOD_AGGRESSIVE" => 1, "MONSTER_MOOD_HOSTILE" => 2, "MONSTER_MOOD_WILD" => 3, _ => 1,
    };

    /// <summary>
    /// Join / flee / fight decision for neutral stacks (exe FUN_008e1ad0). Diplomacy level d = 1 + (Crown of Leadership)
    /// when the hero has Diplomacy (hero vcall 0x174(0x1e) / 0x310), else 0; mood coefficient M = 0.5 / 1 / 1.5 / 2 − 0.2·d
    /// (008da210); threshold T = rand(40..100) · 0.1 · M (008e7840 inclusive); R = hero / creature strength (004eabb0).
    /// R ≥ T: flee or join for free; T − 3/M ≤ R &lt; T: fight or join for money; below: fight. The join roll is
    /// rand(1..100) ≤ chance (008dc380). A money join costs the army's price × max(0, 3 − d) and is offered only when
    /// affordable, else the monsters fight; a zero price (Week of Diplomacy, d ≥ 3) joins for free.
    /// The join offer (008dd0d0, <see cref="JoinOffer"/>) comes first: result 0 → the free join box at once, 1 → fight,
    /// 2 → the check above (mixed armies included).
    /// </summary>
    void StartNeutralEncounter(HeroState h, MapObject mon)
    {
        // The arrival (hero vf 0x74 = 008e2250) meets a monster — stepped onto or met as the guard over the cell (008dce20) —
        // through its script interface's vf 8 (004f1530 → 004b4fe0): OBJECT_TOUCH fires, and the monster's own visit (the
        // fight) follows only while it is enabled. So a script-disabled monster still guards (00c27d20: vf 0x1c) and stops
        // the hero, but is only touched.
        if (ScriptHooks != null && ScriptHooks.InterceptVisit(h, mon))
        {
            Emit(new ObjectVisited(h.Id, mon.Index, "script"));
            return;
        }
        // 004b4fe0 fires the touch trigger before the visit for an enabled monster too (A2C1M4: the portal guards'
        // OBJECT_TOUCH handlers destroy the portal once both are beaten).
        Emit(new ObjectVisited(h.Id, mon.Index, "touch"));
        if (Refused(h, -1, mon.Index)) return;
        var os = S.Obj(mon.Index);
        var guards = os.Guards.Select(g => new Stack(g.Creature, g.Count)).ToList();
        var offer = JoinOffer(h, mon);
        if (offer.Mode == 0) { OfferJoin(h, mon, offer.Stacks, paid: false); return; }
        if (offer.Mode == 1) { StartBattle(h, -1, mon.Index, mon.Pos, guards, siege: false); return; }

        int diplomacy = DiplomacyLevel(h);
        string mood = MonsterAttitude(mon, h.Owner).Mood;
        float moodCoef = MoodCoef(MoodIndex(mood), diplomacy);
        float threshold = X87.Mul(X87.Mul(S.Rng.Range(40, 100), 0.1f), moodCoef);   // 008e1ced: FILD · 0.1f (00e12f10) · M
        float ratio = StrengthRatio(h, guards);
        // 008e1e2d: R < T (or unordered) → not the flee case; 008e1e56: T − 3.0f / M (00e13280) > R (or unordered) → fight.
        bool fleeCase = ratio >= threshold;
        if (!fleeCase && !(X87.Sub(threshold, X87.Div(3f, moodCoef)) <= ratio)) { StartBattle(h, -1, mon.Index, mon.Pos, guards, siege: false); return; }
        int chance = ChanceToJoin(h, guards, mood, diplomacy);
        if (S.Rng.Range(1, 100) <= chance)
        {
            int mul = diplomacy > 0 ? Math.Max(0, 3 - diplomacy) : 3;
            if (fleeCase || mul == 0 || S.MoonWeek == "WEEK_OF_DIPLOMACY") { OfferJoin(h, mon, offer.Stacks, paid: false); return; }
            if (JoinPrice(offer.Stacks, mul) <= (PlayerByIndex(h.Owner)?.Purse[Purse.Gold] ?? 0)) { OfferJoin(h, mon, offer.Stacks, paid: true, priceMul: mul); return; }
            // 008e210d: not enough money → the monsters fight.
        }
        if (fleeCase)
        {
            // 008e1a80: CFleeFightDialogLogEntry — Pursue (fight) or Leave them (CMonsterFleeCmd).
            OfferFleeFight(h, mon.Index, guards);
        }
        else StartBattle(h, -1, mon.Index, mon.Pos, guards, siege: false);
    }

    /// <summary>008da210: M = 0.5f / 1.0f / 1.5f / 2.0f by mood (4 and above → 2.0f), minus chop(d · 0.2f) when d &gt; 0.</summary>
    static float MoodCoef(int mood, int diplomacy)
    {
        float m = mood switch { 0 => 0.5f, 1 => 1f, 2 => 1.5f, _ => 2f };
        return diplomacy > 0 ? X87.Sub(m, X87.Mul(diplomacy, 0.2f)) : m;
    }

    /// <summary>
    /// The hero / creature strength ratio of the join decision (008e1d75): R = <see cref="ArmyPowerRatio"/> stored as a
    /// float; a HERO_SPEC_COURTIER hero (vf 0x190(0x3b)) multiplies it by chop(chop(chop(level) · RPGStats +0x928) + 1.0f)
    /// (008e1da7..008e1dc8).
    /// </summary>
    public float StrengthRatio(HeroState h, IEnumerable<Stack?> guards)
    {
        float r = ArmyPowerRatio(h, guards);
        if (h.Specialization == "HERO_SPEC_COURTIER")
            r = X87.Mul(X87.Add(X87.Mul(X87.Chop(h.Level), (float)CourtierCoef()), 1f), r);
        return r;
    }

    /// <summary>RPGStats +0x928 = combat/HeroSpecializations/Runemage/Courtier_DiplomacyBonusPerLevel (float).</summary>
    double CourtierCoef() => Core.Stats.Get("combat/HeroSpecializations/Runemage/Courtier_DiplomacyBonusPerLevel", 0.1);

    /// <summary>008e1ad0: hero vcall 0x174(0x1e) (Diplomacy) &gt; 0 → 1 + (Crown of Leadership, vcall 0x310 &gt; 0), else 0.</summary>
    public int DiplomacyLevel(HeroState h) =>
        h.HasPerk("HERO_SKILL_DIPLOMACY") ? 1 + (h.HasArtifact("ARTIFACT_CROWN_OF_LEADER") ? 1 : 0) : 0;

    int JoinPrice(List<Stack> guards, int mul) =>
        guards.Sum(g => Core.Creatures.TryGetValue(g.Creature, out var c) ? c.Cost.Gold * g.Count : 0) * mul;

    /// <summary>
    /// CMonsterFleeCmd (execute 0042ad40): the hero lets the monsters go and gains half of Σ count · (creature Exp, or
    /// Health when Exp is 0; FUN_0045a600 / 004baad0) through +0x198, after world vf 0x1b4 (0x0099e500): × HeroesExpCoef / 100
    /// unless the coefficient is 100. That command is the only caller of the world's vf 0x1b4 (SetHeroesExpCoef).
    /// </summary>
    /// <summary>World vf 0x1b4 (0x0099e500): coef · exp / 100 (integer), unchanged at 100.</summary>
    public long ApplyHeroesExpCoef(long exp) => S.HeroesExpCoef != 100 ? S.HeroesExpCoef * exp / 100 : exp;

    /// <summary>World vf 0x1b0 (0x0099e5b0): stores the percentage clamped to 0..1000.</summary>
    public void SetHeroesExpCoef(int percent) => S.HeroesExpCoef = Math.Clamp(percent, 0, 1000);

    void LetMonstersFlee(HeroState h, int monster)
    {
        long total = 0;
        foreach (var g in S.Obj(monster).Guards)
            if (Core.Creatures.TryGetValue(g.Creature, out var c)) total += (long)g.Count * (c.Exp != 0 ? c.Exp : c.Health);
        RemoveObject(monster);
        Emit(new ObjectVisited(h.Id, monster, "monster_fled"));
        GainExperience(h, ApplyHeroesExpCoef(total / 2), modifiersApplied: true);
    }

    /// <summary>
    /// Chance to join (008dc380) over the monster's stacks with a count: mood 10 / 5 / 0 / −5; +5 when every stack has
    /// one alignment and it is the hero's town's (hero vfunc 0x254); +5 when every stack has one town and it is the
    /// hero's; + 5 · (stacks of a creature the hero's army holds, 0045b170) / stacks; + 5 · (stacks the army holds a
    /// upgrade of, 0045b180) / stacks (integer divisions); + 10 · diplomacy level; +20 when every stack has one root
    /// creature (004baf60 three times: record +0x100, the base creature, else the creature itself) and it has the same
    /// base creature (004baf90) as the hero's specialisation creature (hero vf 0x298 = 00b4bf10:
    /// <see cref="SpecialisationCreature"/>).
    /// </summary>
    public int ChanceToJoin(HeroState h, IReadOnlyList<Stack> stacks, string mood, int diplomacy)
    {
        int chance = new[] { 10, 5, 0, -5 }[MoodIndex(mood)];
        static int Align(string town) => town is "TOWN_ACADEMY" or "TOWN_HEAVEN" or "TOWN_PRESERVE" or "TOWN_FORTRESS" ? 1
            : town is "TOWN_DUNGEON" or "TOWN_INFERNO" or "TOWN_NECROMANCY" or "TOWN_STRONGHOLD" ? 2 : 0;
        var defs = stacks.Where(s => s.Count > 0).Select(s => Core.Creatures.GetValueOrDefault(s.Creature))
            .Where(d => d != null).Select(d => d!).ToList();
        int n = defs.Count, same = 0, related = 0;
        var army = h.Army.Live().Select(s => s.Creature).ToHashSet();
        foreach (var cd in defs)
        {
            if (army.Contains(cd.Id)) same++;
            if (cd.Upgrades.Any(army.Contains)) related++;   // 0045b180: the army holds one of its Upgrades
        }
        if (n > 0)
        {
            if (defs.Select(d => Align(d.Town)).Distinct().Count() == 1 && Align(defs[0].Town) == Align(h.Town)) chance += 5;
            if (defs.Select(d => d.Town).Distinct().Count() == 1 && defs[0].Town == h.Town) chance += 5;
            if (same > 0) chance += same * 5 / n;
            if (related > 0) chance += related * 5 / n;
        }
        if (diplomacy > 0) chance += 10 * diplomacy;
        string Root(string c)
        {
            for (int k = 0; k < 3; k++)
                if (Core.Creatures.TryGetValue(c, out var d) && d.BaseCreature.Length > 0 && d.BaseCreature != "CREATURE_UNKNOWN") c = d.BaseCreature;
            return c;
        }
        var roots = defs.Select(d => Root(d.Id)).Distinct().ToList();
        if (roots.Count == 1 && SpecialisationCreature(h.Specialization) is { } sc && SameBaseCreature(roots[0], sc)) chance += 20;
        return chance;
    }

    /// <summary>
    /// Hero vf 0x298 = 00b4bf10: the specialisation (vf 0x194) looked up in the 24 entries {spec, creature, …} of table
    /// 00f75648 (stride 0xc); no entry → none.
    /// </summary>
    public static string? SpecialisationCreature(string? spec) => spec switch
    {
        "HERO_SPEC_PEASANTS" => "CREATURE_PEASANT", "HERO_SPEC_ARCHERS" => "CREATURE_ARCHER",
        "HERO_SPEC_FOOTMEN" => "CREATURE_FOOTMAN", "HERO_SPEC_GRIFFINS" => "CREATURE_GRIFFIN",
        "HERO_SPEC_HOUNDS" => "CREATURE_HELL_HOUND", "HERO_SPEC_SUCCUBUSES" => "CREATURE_SUCCUBUS",
        "HERO_SPEC_BLADE_MASTER" => "CREATURE_BLADE_JUGGLER", "HERO_SPEC_ELVES" => "CREATURE_WOOD_ELF",
        "HERO_SPEC_UNICORNS" => "CREATURE_UNICORN", "HERO_SPEC_ZOMBIES" => "CREATURE_WALKING_DEAD",
        "HERO_SPEC_VAMPIRES" => "CREATURE_VAMPIRE", "HERO_SPEC_GREMLINS" => "CREATURE_GREMLIN",
        "HERO_SPEC_GOLEMS" => "CREATURE_IRON_GOLEM", "HERO_SPEC_MAGES" => "CREATURE_MAGI",
        "HERO_SPEC_SAVAGE" => "CREATURE_SCOUT", "HERO_SPEC_WITCHES" => "CREATURE_WITCH",
        "HERO_SPEC_MINOTAURS" => "CREATURE_MINOTAUR", "HERO_SPEC_AXE_MASTER" => "CREATURE_AXE_FIGHTER",
        "HERO_SPEC_BEAR_RIDERS" => "CREATURE_BEAR_RIDER", "HERO_SPEC_MAGISTER" => "CREATURE_RUNE_MAGE",
        "HERO_SPEC_DEFENDER" => "CREATURE_DEFENDER", "HERO_SPEC_GRIM_FIGHTER" => "CREATURE_ORC_WARRIOR",
        "HERO_SPEC_CENTAUR_MISTRESS" => "CREATURE_CENTAUR", "HERO_SPEC_ORC_ELDER" => "CREATURE_ORCCHIEF_BUTCHER",
        _ => null,
    };

    /// <summary>
    /// The join offer (008dd0d0): Mode = the monster's join mode for the hero's player (interface vfunc 0xc = 004ee9a0,
    /// a per-player array, 2 by default; the map's Courage ALWAYS_JOIN 0 / ALWAYS_FIGHT 1 / CAN_FLEE_JOIN 2); Stacks =
    /// the monster's stacks. A HERO_SPEC_HEIR_OF_UNDEAD hero (vfunc 0x190(0x1d)) facing only Necropolis creatures (town
    /// 7, 004ba910) gets Mode 0 and each count = ((level + 25) · count · 2 + 50) / 100. Herald of Death (skill 0x66,
    /// vfunc 0x174 &gt; 0) turns each creature into its undead counterpart (004bbe50). Fits (result +4, passed to the join
    /// box) = the army takes every stack: a creature the army does not hold uses up one empty slot.
    /// </summary>
    /// <summary>The monster's mood and courage for a player (0-based index; the exe's arrays take the script's id, index + 1).</summary>
    public static (string Mood, string Courage) MonsterAttitude(MapObject mon, int player) =>
        mon.Attitude != null && mon.Attitude.TryGetValue(player + 1, out var a) ? a : (mon.Mood, mon.Courage);

    public (int Mode, List<Stack> Stacks, bool Fits) JoinOffer(HeroState h, MapObject mon)
    {
        int mode = MonsterAttitude(mon, h.Owner).Courage switch { "MONSTER_COURAGE_ALWAYS_JOIN" => 0, "MONSTER_COURAGE_ALWAYS_FIGHT" => 1, _ => 2 };
        var stacks = S.Obj(mon.Index).Guards.Select(g => new Stack(g.Creature, g.Count)).ToList();
        bool allUndead = stacks.All(s => Core.Creatures.TryGetValue(s.Creature, out var c) && c.Town == "TOWN_NECROMANCY");
        if (h.Specialization == "HERO_SPEC_HEIR_OF_UNDEAD" && allUndead)
        {
            mode = 0;
            foreach (var s in stacks) s.Count = (int)((((long)h.Level + 25) * s.Count * 2 + 50) / 100);
        }
        if (h.HasPerk("HERO_SKILL_HERALD_OF_DEATH"))
            foreach (var s in stacks) s.Creature = HeraldOfDeathCreature(s.Creature);
        int free = h.Army.Count(s => s == null);
        var held = h.Army.Where(s => s != null).Select(s => s!.Creature).ToHashSet();
        bool fits = true;
        foreach (var s in stacks)
        {
            if (held.Contains(s.Creature)) continue;
            if (free <= 0) { fits = false; break; }
            free--;
            held.Add(s.Creature);
        }
        return (mode, stacks, fits);
    }

    static readonly string[,] HeraldUndead =
    {
        { "CREATURE_SKELETON", "CREATURE_SKELETON_ARCHER", "CREATURE_SKELETON_WARRIOR" },
        { "CREATURE_WALKING_DEAD", "CREATURE_ZOMBIE", "CREATURE_DISEASE_ZOMBIE" },
        { "CREATURE_MANES", "CREATURE_GHOST", "CREATURE_POLTERGEIST" },
        { "CREATURE_VAMPIRE", "CREATURE_VAMPIRE_LORD", "CREATURE_NOSFERATU" },
        { "CREATURE_LICH", "CREATURE_DEMILICH", "CREATURE_LICH_MASTER" },
        { "CREATURE_WIGHT", "CREATURE_WRAITH", "CREATURE_BANSHEE" },
        { "CREATURE_BONE_DRAGON", "CREATURE_SHADOW_DRAGON", "CREATURE_HORROR_DRAGON" },
    };

    /// <summary>
    /// 004bbe50: a creature without ABILITY_UNDEAD / ABILITY_ELEMENTAL (00b61ba0 0xa / 0xc) of tier 1..7 (def +0x8c)
    /// becomes the table entry (00f2e734 + tier · 0xc + grade · 4) of its tier and grade (004bb980: 0 without a base
    /// creature (+0x100), else 1 + its index in its own Upgrades list (+0x104), 0 when absent).
    /// </summary>
    public string HeraldOfDeathCreature(string creature)
    {
        if (!Core.Creatures.TryGetValue(creature, out var c) || c.Has("ABILITY_UNDEAD") || c.Has("ABILITY_ELEMENTAL") || c.Tier < 1 || c.Tier > 7)
            return creature;
        int grade = 0;
        if (c.BaseCreature is { Length: > 0 } b && b != "CREATURE_UNKNOWN")
        {
            int i = c.Upgrades.IndexOf(creature);
            grade = i >= 0 ? i + 1 : 0;
        }
        return grade <= 2 ? HeraldUndead[c.Tier - 1, grade] : creature;
    }

    /// <summary>
    /// The Pursue! / Leave them box (005a5d90 case 5 and the join box's refusal: CFleeFightNotify 005aa2f0 on the box
    /// 006aeec0 → 006ae0d0, ID_MONSTER_FLEE_BOX): slot 0 (Pursue!, JOIN_PURSUE_TEXTURE) → CAttackHeroCmd (the fight),
    /// slot 1 (Leave them, JOIN_LEAVE_TEXTURE) → CMonsterFleeCmd, slot 2 → CMonsterCancelInteractionCmd (00429650: the
    /// monster's vf 0x18; ours has no cancel).
    /// </summary>
    void OfferFleeFight(HeroState h, int monster, List<Stack> guards)
    {
        S.Choice = new PendingChoice { Kind = "monster_flee", Hero = h.Id, Object = monster, Creatures = guards };
        Emit(new ChoiceOffered(S.Choice.Kind, h.Id, monster, 0, 0));
    }

    void OfferJoin(HeroState h, MapObject mon, List<Stack> guards, bool paid, int priceMul = 3)
    {
        int gold = 0;
        if (paid)
            gold = guards.Sum(g => Core.Creatures.TryGetValue(g.Creature, out var c) ? c.Cost.Gold * g.Count : 0) * priceMul;
        S.Choice = new PendingChoice { Kind = paid ? "join_paid" : "join_free", Hero = h.Id, Object = mon.Index, Gold = gold, Creatures = guards };
        Emit(new ChoiceOffered(S.Choice.Kind, h.Id, mon.Index, gold, 0));
    }

    // ------------------------------------------------------------------ battles

    void StartBattle(HeroState attacker, int defenderHero, int defenderObject, Tile where, List<Stack> defenderArmy, bool siege)
    {
        // Neutral monsters are split by relative power (00855240, from the battle start 00856460).
        if (defenderHero < 0 && defenderObject >= 0 && O(defenderObject).Kind == ObjectKind.Monster)
            defenderArmy = SplitNeutrals(attacker, defenderArmy);
        S.Battle = new PendingBattle
        {
            AttackerHero = attacker.Id, DefenderHero = defenderHero, DefenderObject = defenderObject,
            Where = where, DefenderArmy = defenderArmy, Siege = siege,
        };
        Emit(new BattleRequested(attacker.Id, defenderHero, defenderObject, where, defenderArmy.Select(s => new ArmySlot(s.Creature, s.Count)).ToList()));
    }

    /// <summary>
    /// Neutral stack splitting (exe FUN_00855240, called twice by the battle start 00856460 with the monster army and the
    /// hero). Two or more live stacks are copied as they are (creature +0x1c, count +0x20). One stack: the maximum is 4,
    /// 2 when the creature's combat size (record +0xdc, 004bacc0) is above 2; R = <see cref="ArmyPowerRatio"/> (004eabb0,
    /// the hero's army with the hero / the monsters); from the maximum down to 3 the doubles 00f43e80 = 0.5 and 00f43e78
    /// = 1.0 are tested (n · 8 + 00f43e60): R below the value keeps n, else n − 1, so 4 (R &lt; 0.5), 3 (R &lt; 1), else 2
    /// (an unordered compare also steps down). Then roll Range(1, 100): ≤ 30 → n − 1; ≥ 70 and n below the maximum →
    /// n + 1; n = max(1, min(n, count)). With n &gt; 2 and an upgrade (record +0x104 list non-empty, 004bb420) a second
    /// roll Range(1, 100) &lt; 50 picks Upgrades[Range(1, size) − 1] (004babc0 / 004bb540). Stack i of n gets
    /// count / n + (i &lt; count % n), the upgrade for 0 &lt; i &lt; n − 1 (the middle stacks), the base creature otherwise.
    /// UNVERIFIED: the rolls are drawn from the combat's RNG (combat vf 0xc → vf 0xc(1, 100)) in the exe; ours from the
    /// adventure RNG at the encounter, in the same order.
    /// </summary>
    public List<Stack> SplitNeutrals(HeroState attacker, List<Stack> army)
    {
        if (army.Count >= 2 || army.Count == 0) return army;
        var s = army[0];
        Core.Creatures.TryGetValue(s.Creature, out var cd);
        int max = cd != null && cd.CombatSize > 2 ? 2 : 4;
        float ratio = ArmyPowerRatio(attacker, army);
        int n = max;
        while (n > 2 && !(ratio < SplitThreshold(n))) n--;
        int r = S.Rng.Range(1, 100);
        if (r <= 30) n--;
        else if (r >= 70 && n < max) n++;
        int count = s.Count;
        if (count <= n) n = count;
        if (n < 1) n = 1;
        string? upgrade = null;
        if (n > 2 && cd is { Upgrades.Count: > 0 } && S.Rng.Range(1, 100) < 50)
            upgrade = cd.Upgrades[S.Rng.Range(1, cd.Upgrades.Count) - 1];
        var result = new List<Stack>(n);
        int each = count / n, rest = count % n;
        for (int i = 0; i < n; i++)
            result.Add(new Stack(upgrade != null && i > 0 && i < n - 1 ? upgrade : s.Creature, each + (i < rest ? 1 : 0)));
        return result;
    }

    /// <summary>The doubles of 00855240's table (n · 8 + 00f43e60): n = 4 → 0.5 (00f43e80), n = 3 → 1.0 (00f43e78).</summary>
    static double SplitThreshold(int n) => n == 4 ? 0.5 : 1.0;

    /// <summary>
    /// Builds the H5.Combat battle for the pending encounter. Side 0 is the attacking hero, side 1 the
    /// defender (hero, garrison or neutrals). Next-battle morale/luck bonuses are applied to the heroes.
    /// </summary>
    /// <param name="simulated">
    /// A combat nobody plays (quick combat; the exe's simulated combat, combat vf 0x108): the saved tactics
    /// arrangements are neither restored (004db990) nor saved (004d93b0).
    /// </param>
    public BattleState CreatePendingBattle(ulong seed, bool simulated = false)
    {
        var pb = S.Battle ?? throw new InvalidOperationException("no pending battle");
        var att = S.Hero(pb.AttackerHero)!;
        var attackerSetup = new ArmySetup { Hero = ToInstance(att), Army = att.Army.ToSlots() };
        var defHero = BattleDefenderHero(pb);
        // The defender's records name the stack objects of its army: the hero's, else the town garrison's or a garrison object's. The copy taken
        // when the battle was posted may predate their numbering (stacks made in the same command), so the ids are read
        // from the army itself while it still is that copy.
        var defArmy = (defHero != null ? pb.VirtualHero == null ? defHero.Army : null
            : pb.DefenderObject >= 0 && S.Town(pb.DefenderObject) is { } garrisonTown ? garrisonTown.Garrison
            : pb.DefenderObject >= 0 && pb.DefenderObject < Map.Objects.Count && IsArmyHolder(O(pb.DefenderObject))
              && S.Objects.TryGetValue(pb.DefenderObject, out var held) && held.Guards.Count == 0 ? held.Army : null)?.Live().ToList();
        bool sameArmy = defArmy != null && defArmy.Count == pb.DefenderArmy.Count
            && defArmy.Zip(pb.DefenderArmy).All(x => x.First.Creature == x.Second.Creature && x.First.Count == x.Second.Count);
        var defenderSetup = new ArmySetup
        {
            Hero = defHero != null ? ToInstance(defHero) : null,
            Army = pb.DefenderArmy.Select((s, i) => new ArmySlot(s.Creature, s.Count) { StackId = sameArmy ? defArmy![i].Id : s.Id }).ToList(),
        };
        // The Sphinx's mirror battle: the defender's combat hero and stacks are built from the attacking hero (00c56b90).
        if (pb.MirrorOfAttacker) defenderSetup = new ArmySetup { Hero = ToInstance(att), Army = att.Army.ToSlots() };
        // Town assault: fortifications, moat, towers, Guard Post, and town combat bonuses.
        var town = pb.VirtualTown ?? (pb.DefenderObject >= 0 ? S.Town(pb.DefenderObject) : null);
        TownCombatBonus? defBonus = null, attBonus = null;
        if (town != null)
        {
            (defBonus, attBonus) = TownBonuses(town);
            if (defenderSetup.Hero is { } dh)
            {
                dh.SpellPower += defBonus.HeroSpellPower; dh.Knowledge += defBonus.HeroKnowledge; dh.Defence += defBonus.HeroDefence;
                // 00c55450 (Academy grail): the current mana rises by what the knowledge added to the maximum.
                if (defBonus.HeroKnowledge != 0 && defHero != null && dh.Mana >= 0)
                    dh.Mana += Math.Max(0, MaxMana(defHero, defBonus.HeroKnowledge) - MaxMana(defHero));
            }
        }
        // The saved tactics arrangement of each army's owner (army owner vf 0x1c: the hero's, else the town's), for an
        // army whose player is a person (004db990: the player's vf 0x18c "computer" is false). The Sphinx's copy has no player.
        if (!simulated)
        {
            if (Player(att.Owner) is { Human: true }) attackerSetup.Placements = att.Placements;
            defenderSetup.Town = town != null;
            if (!pb.MirrorOfAttacker)
            {
                if (defHero != null) { if (Player(defHero.Owner) is { Human: true }) defenderSetup.Placements = defHero.Placements; }
                else if (town != null && Player(town.Owner) is { Human: true }) defenderSetup.Placements = town.Placements;
            }
        }
        // StartCombat's AdvMapTownCombat arena (an ambush, loader 00854e10 → 00854540): the record's walls, every item at
        // level 1, for a defender without a town.
        var ambushWalls = town == null && pb.Arena != null ? new SiegeSetup { Town = "TOWN_NO_TYPE", FortLevel = 1, Arena = pb.Arena } : null;
        var state = BattleSetup.Create(Core, attackerSetup, defenderSetup, seed, siege: town != null ? SiegeFor(town) : ambushWalls,
            ground: town == null && ambushWalls == null ? ArenaGroundOf(pb) : null, week: S.MoonWeek, humanSides: QuickCombat.HumanSides(this));
        state.Simulated = simulated;
        state.Heroes[0].Morale += att.NextBattleMorale; state.Heroes[0].Luck += att.NextBattleLuck;
        // Runes are paid from the owner's resources (exe FUN_00419f00 / FUN_00419ad0: the combat hero is the adventure hero).
        foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
            if (h != null && PlayerByIndex(h.Owner) is { } owner) state.Heroes[side].Resources = (int[])owner.Purse.R.Clone();
        if (defHero != null) { state.Heroes[1].Morale += defHero.NextBattleMorale; state.Heroes[1].Luck += defHero.NextBattleLuck; }
        if (pb.MirrorOfAttacker) { state.Heroes[1].Morale += att.NextBattleMorale; state.Heroes[1].Luck += att.NextBattleLuck; }
        if (defBonus != null) AddSide(state.SideBonuses[1], defBonus);
        if (attBonus != null) AddSide(state.SideBonuses[0], attBonus);
        // The grail terms of the adventure hero's getters the combat hero reads (00bbff00 luck → hero vf 8 = 00b4ca10;
        // attack vf 0x10 = 00b4cc50): the combat side builds the other terms itself (BattleSetup.MakeHero).
        foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
        {
            if (h == null) continue;
            state.Heroes[side].Attack += GrailAttackTerm(h);
            state.Heroes[side].Luck += GrailLuckTerm(h);
        }
        // DenyAIHeroFlee & co. (exe FUN_00c972d0): the AI hero neither flees nor surrenders; the denial reaches the
        // combat AI's flee decision (OriginalBattleAI.RetreatDecision) through the side's retreat gate.
        if (AiFleeDenied(att, defHero)) state.RetreatDenied[0] = true;
        if (defHero != null && AiFleeDenied(defHero, att)) state.RetreatDenied[1] = true;
        // CCombatArmy::CanRetreat (004d9e20) reason 8: the army's player owns no town with a tavern.
        for (int side = 0; side < 2; side++)
            if (BattleSideOwner(pb, side) is var owner && owner >= 0 && !OwnsTavernTown(owner)) state.NoTavernTown[side] = true;
        // Pile of Skulls (player +0x1c8, read at the battle start 008ab4d0): the side player's towns with ability 0x2c.
        for (int side = 0; side < 2; side++)
            if (BattleSideOwner(pb, side) is var owner && owner >= 0) state.PileOfSkulls[side] = PileOfSkullsTowns(owner);
        // Altars of Primal Chaos (player record +4 = +0x19c, read by Elemental Chains 004b0d80 through the combat hero's
        // player: hero vf 0x10 → vf 4 → vf 0x20 = 00500bf0, then +4): the hero's player's towns with ability 0x1b.
        foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
            if (h != null && h.Owner >= 0)
            {
                state.Heroes[side].ElementalAltars = PrimalChaosAltars(h.Owner);
                // Player record +0x18 / +0x24 (recount 004fcc70: += ability 5 / 0xb), read through the hero's player.
                state.Heroes[side].InfernalLooms = TownsOf(h.Owner).Count(t => t.Type == Towns.Inferno && t.Level("TB_SPECIAL_1") > 0);
                state.Heroes[side].AvengerBrotherhoods = TownsOf(h.Owner).Count(t => t.Type == Towns.Sylvan && t.Level("TB_SPECIAL_0") >= 2);
            }
        // What the combat AI's flee decision (00c972d0) reads from the adventure hero and its player.
        foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
            if (h != null) state.AiRetreat[side] = AiRetreatInfoFor(h);
        // The armies' killed-creature lists (army +0x44), read by the winner's rewards 00af5b80 after the battle.
        state.Kills = new[] { new List<KillRecord>(), new List<KillRecord>() };
        // Ghost Mode: a neutral stack's ghost possession, rolled by the combat at each activation (008a6c40 → 008a19e0).
        if (GhostPossessHook != null && defHero == null && pb.DefenderObject >= 0 && pb.DefenderObject < Map.Objects.Count
            && O(pb.DefenderObject).Kind == ObjectKind.Monster)
            state.GhostPossess = GhostPossessHook(pb.DefenderObject, att.Owner);
        return state;
    }

    /// <summary>
    /// The adventure part of the combat AI's flee decision (00c972d0): the hero's artifact value FUN_00c96ea0 = Σ over the
    /// backpack (hero vf 0x74) and the worn slots (vf 0x78) of max(AI artifact value 004ea2f0, gold cost 00ca6410), its
    /// experience (vf 0x1a4) and the owner's hire price without a town (00b4ced0 at 0x00c9758a).
    /// GAP-detail: 00ca6410's week argument (combat vf 0x3c) is not applied.
    /// </summary>
    public H5.Combat.AiRetreatInfo AiRetreatInfoFor(HeroState h)
    {
        long value = 0;
        foreach (var a in h.Backpack.Concat(h.Artifacts))
        {
            long cost = Core.Artifacts.TryGetValue(a, out var d) ? d.CostOfGold : 0;
            value += Math.Max(AI.OriginalAdventureAI.ArtifactItemValue(this, AiStats, a), cost);
        }
        int hire = PlayerByIndex(h.Owner) is { } owner ? HireCost(owner) : 0;
        return new H5.Combat.AiRetreatInfo { ArtifactValue = value, Experience = h.Experience, HireCost = hire };
    }

    /// <summary>The defending hero of a pending battle: a hero of the map, or the garrison hero of a virtual town.</summary>
    public HeroState? BattleDefenderHero(PendingBattle pb) => pb.VirtualHero ?? (pb.DefenderHero >= 0 ? S.Hero(pb.DefenderHero) : null);

    /// <summary>The player owning a side of the pending battle (0 attacking hero, 1 defending hero or town), -1 for none.</summary>
    public int BattleSideOwner(PendingBattle pb, int side)
    {
        if (side == 0) return S.Hero(pb.AttackerHero)?.Owner ?? -1;
        if (BattleDefenderHero(pb) is { } dh) return dh.Owner;
        if (pb.VirtualTown is { } vt) return vt.Owner;
        return pb.DefenderObject >= 0 && S.Town(pb.DefenderObject) is { } t ? t.Owner : -1;
    }

    /// <summary>CanRetreat's town loop (004d9e20): any town of the player (player vf 0xc4) with TB_TAVERN (town vf 0x34(4)) built.</summary>
    /// <summary>
    /// Player record +4 (+0x19c; recount 004fcc70 at 004fcd2c: +1 per town of the player's list, vf 0xc4, whose HasAbility(0x1b)
    /// holds — table 00f7c998: Dungeon (6) TB_SPECIAL_1 level &gt;= 2 (00cce1c0 compares SETGE), the Altar of Primal Chaos).
    /// </summary>
    public int PrimalChaosAltars(int player) => TownsOf(player).Count(t => t.Type == Towns.Dungeon && t.Level("TB_SPECIAL_1") >= 2);

    /// <summary>
    /// Player +0x1c8 (recount 004fcd80: +1 per town of the player's list, vf 0xc4, whose HasAbility(0x2c) holds — Stronghold
    /// TB_SPECIAL_4, Pile of Skulls). The recount's call times are not traced; the count is taken at the battle start.
    /// </summary>
    public int PileOfSkullsTowns(int player) => TownsOf(player).Count(t => t.Type == Towns.Stronghold && t.Level("TB_SPECIAL_4") > 0);

    public bool OwnsTavernTown(int player) => TownsOf(player).Any(t => t.Level("TB_TAVERN") >= 1);

    /// <summary>
    /// The ransom CFinishCombat takes for a surrender (00af64b0 case 3 → the loser army's vf 0xf4 = 004da9a0):
    /// half the gold value of the surviving army (creature gold cost × count, reserve stacks included), truncated.
    /// </summary>
    public long RansomCost(IEnumerable<ArmySlot> survivors) =>
        survivors.Sum(s => Core.Creatures.TryGetValue(s.Creature, out var cd) ? (long)cd.Cost.Gold * s.Count : 0) / 2;

    /// <summary>
    /// A hero leaves the battle alive (CFinishCombat 00af64b0, then the loser player's 004fe770 flee / 004fe890
    /// surrender). Flight (case 2): the army is emptied (hero vf 0x48 → 0045a590) and the hero's flee handler runs
    /// (vf 0x1d8 = 00b52e00: hero vf 0x1f0(false) = the one-creature army of <see cref="GiveStartingArmy"/>, then the
    /// surrender flag +0x22e cleared). Surrender (case 3): the army is kept, the ransom is paid at
    /// once (loser's gold − cost, not below 0; the winner's player + cost) and vf 0x1dc = 00b52e50 sets +0x22e. Both then
    /// go through 004fe360: the hero leaves the player (004fe000) and the SAME hero object (level, skills, artifacts,
    /// spells) is put into that player's own tavern: the first empty slot of the two, else a random slot, whose hero
    /// returns to the pool. With both slots taken, 004fe360 picks at random (world vf 0x94 -> vf 0x20, % n) among the slots
    /// whose hero is not both held (<see cref="HeroState.TavernHold"/>, vf 0x1e0) and in the pool's keep set (+0x60, vf 0x4c;
    /// <see cref="AdvState.TavernKeepAfterDeath"/>), else among both. The retreating hero gets the hold flag (00b52cd0).
    /// A hero in his player's reserve list (player +0x4c..+0x50: vf 0x168 = 004fc900 contains, vf 0x16c = 004ffc20 adds the
    /// map's ReserveHeroes at game start, vf 0x170 = 004ff920 UnreserveHero, vf 0x174 = 004fedf0 DeployReserveHero) skips
    /// 004fe360: 004fe770 / 004fe890 run only 004fe000, so he enters neither the pool nor a tavern and stays in the reserve,
    /// which DeployReserveHero (in the reserve, not owned) puts on the map again as the same hero (<see cref="ScriptDeployHero"/>).
    /// Any other hero 004fe360 places only when he is in the pool's list +0x48 (vf 0x3c, <see cref="InPoolList"/>) or its
    /// return set +0x54 (vf 0x48, <see cref="AdvState.TavernReturnAfterDeath"/>); else he only leaves the player — a
    /// ScenarioHero that the map does not make rollable, or a hero outside the map's AvailableHeroes.
    /// </summary>
    void RetreatHero(HeroState h, bool surrender, List<ArmySlot> survivors, HeroState? winner, bool ransom = true,
        bool log = true, string? reason = null)
    {
        if (log) LogHeroBeaten(h, winner, toTavern: true);
        NoticeLeavingHero(h);   // 004fe770 at 0x004fe841 / 004fe890 at 0x004fe961
        var p = PlayerByIndex(h.Owner);
        if (surrender && ransom)
        {
            long cost = RansomCost(survivors);
            if (p != null) GiveOne(p, Purse.Gold, -(int)Math.Min(cost, Math.Max(0, p.Purse[Purse.Gold])));
            if (winner != null && PlayerByIndex(winner.Owner) is { } wp) GiveOne(wp, Purse.Gold, (int)Math.Min(int.MaxValue, cost));
        }
        else GiveStartingArmy(h, full: false);
        RemoveHeroShip(h);   // world vf 0xf0 = 00994040
        h.Alive = false;
        h.Retreat = surrender ? 2 : 1;
        h.InTown = -1;
        h.Garrisoned = false;
        h.TavernHold = true;
        if (p != null && !InReserve(h) && (InPoolList(h.DefId) || S.TavernReturnAfterDeath.Contains(h.DefId)))
        {
            if (!S.HeroPool.Contains(h.DefId)) S.HeroPool.Add(h.DefId);
            int slot = Array.IndexOf(p.Tavern, null);
            if (slot < 0)
            {
                var cand = Enumerable.Range(0, p.Tavern.Length).Where(i => !(TavernSlotHeld(p.Tavern[i]) && S.TavernKeepAfterDeath.Contains(p.Tavern[i]!))).ToList();
                slot = cand.Count > 0 ? cand[(int)(NextRand32() % (uint)cand.Count)] : (int)(NextRand32() % (uint)p.Tavern.Length);
            }
            p.Tavern[slot] = h.DefId;
        }
        Emit(new HeroRemoved(h.Id, reason ?? (surrender ? "surrendered" : "fled"), winner?.Id ?? -1));   // 004fe770 → 004fe000(hero, winner)
        ObjEventHeroLost(h.Owner);
    }

    /// <summary>
    /// A hero beaten and not retreating (CFinishCombat 00af64b0 case 1 → world vf 0xf4 → the owner's 004fe5b0 with the
    /// winner as killer; the Sphinx's mirror battle passes the hero himself): logged once (<see cref="LogHeroBeaten"/>);
    /// a hero in the pool's return set (pool vf 0x48, <see cref="AdvState.TavernReturnAfterDeath"/>) takes the flight path
    /// (vf 0x140 = 004fe770: <see cref="RetreatHero"/>), any other one <see cref="HeroDeath"/> — the same hero object
    /// back to the pool with one creature (was: a new hero from his definition at the next hire).
    /// </summary>
    void BattleDeath(HeroState h, HeroState? killer)
    {
        LogHeroBeaten(h, killer, toTavern: false);
        if (S.TavernReturnAfterDeath.Contains(h.DefId)) RetreatHero(h, surrender: false, new List<ArmySlot>(), killer, log: false, reason: "defeated");
        else HeroDeath(h, "defeated", killer);
    }

    /// <summary>Whether the hero is in his owner's reserve list (player vf 0x168 = 004fc900; map ReserveHeroes, UnreserveHero removes).</summary>
    bool InReserve(HeroState h) =>
        h.Owner >= 0 && h.Owner < Map.Players.Count && Map.Players[h.Owner].ReserveHeroes.Contains(h.DefId, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The hero a tavern hire brings (004fec50): a hero that fled or surrendered is the same object again (its surrender
    /// flag cleared, vf 0x1ec) with the army it has (004fec50 generates none: a fled hero brings the one creature
    /// 00b52e00 gave it, a surrendered one its survivors, either replaced when he re-entered a slot through a refill),
    /// otherwise a new one from the hero's definition with the army his slot gave him (<see cref="PlayerState.TavernArmy"/>,
    /// 004fd600 vfunc 0x1f0 at slot entry).
    /// </summary>
    HeroState HireHero(string defId, int owner, Tile pos, out bool returning)
    {
        var h = S.Heroes.Find(x => !x.Alive && x.Retreat != 0 && x.DefId == defId);
        returning = h != null;
        if (h == null)
        {
            h = HeroFromDef(Heroes[defId], owner, pos);
            SetUpHeroBook(h);
            var p = PlayerByIndex(owner);
            int slot = p == null ? -1 : Array.IndexOf(p.Tavern, defId);
            if (slot >= 0)
                for (int i = 0; i < h.Army.Length; i++) h.Army[i] = p!.TavernArmy[slot][i] is { } st ? new Stack(st.Creature, st.Count) : null;
            else GiveStartingArmy(h);
            return h;
        }
        h.Alive = true;
        h.Retreat = 0;
        h.Owner = owner;
        h.Pos = pos;
        h.InBoat = false;
        h.BoatId = -1;
        RejoinHeroList(h);
        return h;
    }

    /// <summary>The army an offered hero shows and would bring (the tavern's army view 00638d90 reads the hero's own army).</summary>
    public Stack?[] TavernOfferArmy(PlayerState p, string defId)
    {
        if (S.Heroes.Find(x => !x.Alive && x.Retreat != 0 && x.DefId == defId) is { } back) return back.Army;
        int slot = Array.IndexOf(p.Tavern, defId);
        return slot >= 0 ? p.TavernArmy[slot] : State.Army.Empty();
    }

    static void ClearBattleBonuses(HeroState h)
    {
        h.VisitedSinceBattle.Clear();
        h.NextBattleMorale = h.NextBattleLuck = 0;
        h.NextBattleAttack = h.NextBattleDefence = h.NextBattleHitPoints = h.NextBattleInitiative = h.NextBattleSpeed = 0;
    }

    /// <summary>
    /// Warpath after a won battle (00af3670 @ 00af382f..00af385e): a hero with HERO_SKILL_PATH_OF_WAR (vf 0x174(0xb1) &gt; 0)
    /// gets movement vf 0x100(vf 0xf4 + RPGStats +0x700 PathOfWar_MovePointsBonus: stock 250, MMH 5.5 150). Was the fan
    /// manual's fixed 350.
    /// </summary>
    public void WarpathMovement(HeroState h)
    {
        if (h.Perks.Contains("HERO_SKILL_PATH_OF_WAR"))
            h.MovePoints += (int)Core.Stats.Get("combat/HeroSkills/Barbarian/PathOfWar_MovePointsBonus", 0);
    }

    HeroInstance ToInstance(HeroState h)
    {
        Heroes.TryGetValue(h.DefId, out var def);
        return new HeroInstance
        {
            DisplayName = h.Name, Shared = def, Experience = (int)Math.Min(int.MaxValue, h.Experience), Level = h.Level,
            Army = h.Army.ToSlots(), Artifacts = h.Artifacts.ToList(),
            Attack = h.Attack, Defence = h.Defence, SpellPower = h.SpellPower, Knowledge = h.Knowledge,
            Skills = h.Skills.ToList(), Perks = h.Perks.ToList(), Spells = ManaBookSpells(h),
            Wands = WandEntries(h).Select(w => new SpellCharge { Spell = w.Spell!, Charges = w.Charges }).ToList(),
            Book = BookEntries(h),
            Ballista = h.Ballista, FirstAidTent = h.FirstAidTent, AmmoCart = h.AmmoCart, Mana = h.Mana,
            FavoriteEnemies = h.FavoriteEnemies.Where(e => e.Length > 0).ToList(),
            // Morale and luck ([0], [1]) are added to the combat heroes by CreatePendingBattle.
            BattleBonus = new[] { 0, 0, h.NextBattleAttack, h.NextBattleDefence, h.NextBattleHitPoints, h.NextBattleInitiative, h.NextBattleSpeed },
        };
    }

    /// <summary>
    /// 00af5dd0 → 009c97a0: every other player still in the game (vf 0x6c == 1) on the same team as the hero's player
    /// (00a85030) gets a TEAM_COMBAT_WON / TEAM_COMBAT_LOST announcement (hero / player / with_hero / with_player).
    /// </summary>
    void AnnounceCombat(HeroState hero, HeroState with, bool won)
    {
        if (hero.Owner < 0) return;
        foreach (var p in S.Players)
            if (p.Index != hero.Owner && p.Alive && SameTeam(p.Index, hero.Owner))
                Emit(new TeamCombatResult(p.Index, hero.Id, with.Id, won));
    }

    /// <summary>
    /// The finish's write-back of a side (army vf 0x54 = 004dc920 @ 004dccb0..004dcd68, for a side with a hero): each of
    /// its war machines that is dead (unit vf 0x7c → vf 0x5c) is taken from the hero (hero vf 0x6c(record type +0x1c))
    /// unless kept by the hero's skill (vf 0x174): the Ballista (type 1) by HERO_SKILL_WILDFIRE (0x82) or
    /// HERO_SKILL_BALLISTA (0x17), the First Aid Tent (3) by HERO_SKILL_FIRST_AID (0x16), the Ammo Cart (4) by
    /// HERO_SKILL_CATAPULT (0x18); any other type (the Catapult, 2) is always taken. Was: no war machine was ever lost.
    /// </summary>
    static void LoseWarMachines(HeroState h, ArmyOutcome? outcome)
    {
        if (outcome == null) return;
        foreach (var m in outcome.LostMachines)
            switch (m)
            {
                case "WAR_MACHINE_BALLISTA":
                    if (!h.Perks.Contains("HERO_SKILL_WILDFIRE") && !h.Perks.Contains("HERO_SKILL_BALLISTA")) h.Ballista = false;
                    break;
                case "WAR_MACHINE_FIRST_AID_TENT":
                    if (!h.Perks.Contains("HERO_SKILL_FIRST_AID")) h.FirstAidTent = false;
                    break;
                case "WAR_MACHINE_AMMO_CART":
                    if (!h.Perks.Contains("HERO_SKILL_CATAPULT")) h.AmmoCart = false;
                    break;
            }
    }

    string? DoResolveBattle(ResolveBattleCmd c)
    {
        var pb = S.Battle!;
        S.Battle = null;
        // A combat its script closed with Break (H5.Combat Battle.Break: CCloseCombat 004e0f10 without the finish
        // 00af6680): no winner, nothing written back, no result recorded.
        if (c.EndReason == H5.Combat.Battle.BreakReason) return null;
        var att = S.Hero(pb.AttackerHero)!;
        var defHero = BattleDefenderHero(pb);
        bool virtualHero = pb.VirtualHero != null;
        bool attackerWon = c.WinnerSide == 0;
        // The loser left alive (CFinishCombat 00af64b0 cases 2 flee / 3 surrender); either side can retreat.
        if (c.EndReason.Length == 0 && c.AttackerFled && !attackerWon) c = c with { EndReason = "fled" };
        bool retreat = c.EndReason is "fled" or "surrender", surrender = c.EndReason == "surrender";
        bool attRetreated = retreat && !attackerWon, defRetreated = retreat && attackerWon && defHero != null;
        // The defending side's owner (side vf 4): the hero's, else the caravan's, the town's or the army object's.
        int defOwner = defHero?.Owner ?? (pb.DefenderCaravan >= 0 ? pb.DefenderCaravanOwner
            : pb.VirtualTown is { } vtown ? vtown.Owner
            : pb.DefenderObject >= 0 ? S.Town(pb.DefenderObject)?.Owner ?? (S.Objects.TryGetValue(pb.DefenderObject, out var dos) ? dos.Owner : -1) : -1);
        if (attackerWon) LogBattle(att.Owner, defOwner); else LogBattle(defOwner, att.Owner);
        // 00af64b0: with a hero on both sides, 00af5dd0 tells the allies of each (the winner's first).
        if (defHero != null && !virtualHero) { var (w, l) = attackerWon ? (att, defHero) : (defHero, att); AnnounceCombat(w, l, true); AnnounceCombat(l, w, false); }
        // Spell points spent in the battle stay spent (exe: the combat hero is the adventure hero).
        if (c.HeroMana is { Length: 2 } mana) { att.Mana = Math.Max(0, mana[0]); if (defHero != null) defHero.Mana = Math.Max(0, mana[1]); }
        // Wand charges spent in the battle (00bbf610 -> 00ca62f0 on the adventure hero's own charge objects).
        if (c.WandCharges is { Length: 2 } wc)
            foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
                if (h != null && wc[side] is { } left)
                {
                    var wands = WandEntries(h);
                    for (int i = 0; i < wands.Count && i < left.Length; i++) wands[i].Charges = Math.Clamp(left[i], 0, wands[i].MaxCharges);
                }
        // Rune costs paid in the battle (H5.Combat HeroState.ResourcesSpent) leave the owners' purses.
        if (c.ResourcesSpent is { Length: 14 } spent)
            foreach (var (side, h) in new[] { (0, (HeroState?)att), (1, defHero) })
                if (h != null && PlayerByIndex(h.Owner) is { } owner)
                {
                    for (int i = 0; i < 7; i++) owner.Purse[i] = Math.Max(0, owner.Purse[i] - spent[side * 7 + i]);
                    PurseChanged(owner);
                }
        if (pb.MirrorOfAttacker)
        {
            ResolveMirrorBattle(c, pb, att, attackerWon, retreat, surrender);
            return null;
        }

        // Experience: killed creatures' Exp (p.298), neutral difficulty coefficient, +500 for a defeated hero.
        long ExpFor(List<Stack> before, List<ArmySlot> after)
        {
            long sum = 0;
            foreach (var g in before.GroupBy(s => s.Creature))
            {
                int start = g.Sum(s => s.Count), left = after.Where(a => a.Creature == g.Key).Sum(a => a.Count);
                // exe FUN_004d9c60: the creature's Exp (record +0x80), its hit points when Exp < 1.
                if (Core.Creatures.TryGetValue(g.Key, out var cd)) sum += (long)Math.Max(0, start - left) * (cd.Exp >= 1 ? cd.Exp : cd.Health);
            }
            return sum;
        }

        long expAtt = ExpFor(pb.DefenderArmy, c.DefenderSurvivors);
        double neutralCoef = 1;
        // Captured before the survivors replace the attacker's army (the defender's experience and necromancy
        // need the attacker's pre-battle stacks).
        var attackerBefore = att.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList();
        static IEnumerable<(string, int)> Killed(List<Stack> before, List<ArmySlot> after) =>
            before.GroupBy(s => s.Creature).Select(g => (g.Key, g.Sum(s => s.Count) - after.Where(a => a.Creature == g.Key).Sum(a => a.Count)));
        if (defHero == null && pb.DefenderObject >= 0 && O(pb.DefenderObject).Kind == ObjectKind.Monster)
        {
            var coefs = Db.Stats.Node(S.Campaign ? "adventure/NeutralsInCampaign/ExpCoefs" : "adventure/NeutralsNotInCampaign/ExpCoefs")?.Elements("Item").ToList();
            if (coefs is { Count: > 0 }) neutralCoef = XmlHelpers.ParseDouble(coefs[Math.Min(S.Difficulty, coefs.Count - 1)].Value, 1);
        }
        // exe FUN_00af3430: +500 for a defeated hero, Talented Warrior, neutral coefficient, Enlightenment & co, week.
        // +500 only when the defending hero is lost, not when he fled or surrendered (exe 004d99b0 via 00af3430).
        // The town's +500 is the battle's second bonus (00af34e4: the defending army holds the town), not a capture award.
        bool townBattle = pb.VirtualTown != null || pb.DefenderObject >= 0 && O(pb.DefenderObject).Kind == ObjectKind.Town;
        expAtt = BattleExperience(att, expAtt, opponentHeroLost: defHero != null && !defRetreated, neutralCoef, opponentTown: townBattle);
        var (combatResult, savedArmies) = SavedCombatRecord(c, pb, att, defHero, attackerBefore);

        // The army of a hero that fled is emptied by RetreatHero (0045a590), a surrendered hero keeps its survivors.
        SaveArrangement(att.Placements, SetArmy(att.Army, c.AttackerSurvivors, c.AttackerOutcome), c.AttackerOutcome, town: false);
        ClearBattleBonuses(att);
        if (defHero != null)
        {
            SaveArrangement(defHero.Placements, SetArmy(defHero.Army, c.DefenderSurvivors, c.DefenderOutcome), c.DefenderOutcome, town: pb.DefenderObject >= 0 && S.Town(pb.DefenderObject) != null);
            ClearBattleBonuses(defHero);
        }
        LoseWarMachines(att, c.AttackerOutcome);
        if (defHero != null) LoseWarMachines(defHero, c.DefenderOutcome);
        if (pb.DefenderCaravan >= 0) ResolveCaravanBattle(pb, attackerWon ? new List<ArmySlot>() : c.DefenderSurvivors, attackerWon ? null : c.DefenderOutcome);

        // Hero kill counters (hero vtable +0x60, read by the Avenger's Guild list check 009a8be0 and KILL_CREATURES
        // quests). The writer is 00af2740, from the winner's rewards 00af5b80 (battle end 00af6680, only when the winning
        // side (CCombat vf 0xec = 00af27f0: +0x90 when the result +0x9c is 2, else +0x8c) has a hero): for each stack of
        // the losing side (vf 0xf0 = 00af2810 → vf 0x84, 0x24-byte entries) with start count +8 − end count +0xc > 0,
        // counter vf 4 (00a844d0)(creature +0x1c, that number). The loser's hero records nothing.
        // 00af6680 (00af69a3): the rewards run only when CCombat +0xf5 is clear — set by the result record 00af19a0
        // from the winning side's army vf 0xe8 (004d8b00, defeated); see WinnerDefeated below.
        bool rewards = !c.WinnerDefeated;
        if (rewards && attackerWon) AddKills(att, Killed(pb.DefenderArmy, c.DefenderSurvivors));
        else if (rewards && defHero != null) AddKills(defHero, Killed(attackerBefore, c.AttackerSurvivors));
        if (attackerWon)
        {
            Emit(new BattleResolved(0, expAtt) { Result = combatResult, Armies = savedArmies });
            // A virtual town's garrison hero is on no list: nothing to retreat or to remove; his artifacts are looted.
            if (virtualHero) { if (!defRetreated) LootDefeatedHero(att, defHero!); }
            else if (defRetreated) RetreatHero(defHero!, surrender, c.DefenderSurvivors, att);
            else if (defHero != null)
            {
                // CFinishCombat 00af64b0 case 1 (after the winner's rewards 00af5b80 in 00af6680): the loser's artifacts.
                LootDefeatedHero(att, defHero);
                BattleDeath(defHero, att);
            }
            if (pb.DefenderObject >= 0)
            {
                var o = O(pb.DefenderObject);
                var os = S.Obj(o.Index);
                os.Guards.Clear();
                Array.Fill(os.Army, null);
                switch (o.Kind)
                {
                    case ObjectKind.Monster:
                        RumourMonsterBeaten(att, pb.DefenderArmy);
                        RemoveObject(o.Index);
                        // 00af6680 (00af6bc0): a beaten map monster is removed (IAdvMapGuarded vf 0xc), then checker slot 15
                        // with the winning side's hero.
                        ObjEventNeutralsDefeated(att);
                        break;
                    case ObjectKind.Town when S.Town(o.Index) is { } t:
                        t.Garrison = State.Army.Empty();
                        CaptureTown(att, t, afterBattle: true);
                        break;
                    case ObjectKind.Building:
                        LootBank(att, o, os);
                        break;
                    default:
                        // Guarded pickups/mines: continue the visit now that the guards are gone.
                        Visit(att, o);
                        break;
                }
            }
            if (pb.VirtualTown is { } vt)
            {
                vt.Garrison = State.Army.Empty();
                CaptureVirtualTown(att, vt, pb.VirtualTownRecord, pb.VirtualHero);
                KeepVirtualTown(pb, vt);
            }
            GainExperience(att, expAtt, modifiersApplied: true);
            var lost = KillList(c.Kills, 1, Killed(pb.DefenderArmy, c.DefenderSurvivors));
            if (rewards)
            {
                NecromancyRaise(att, lost.Where(k => !k.Copy).Select(k => (k.Creature, k.Count)));   // exe FUN_00c26be0
                SpoilsOfWar(att, lost);   // exe FUN_00af4010
            }
            // A winner left without stacks (e.g. only summoned creatures won) stays on the map: the finish 00af6680 runs
            // 00af64b0 for the loser only and has no army-count test on the winner (its one 0045a320 call, 00af6ad2,
            // removes a beaten map monster).
            if (rewards)
            {
                WarpathMovement(att);
                ApplyPendingTeleport(att);   // 00af3670: the winner's held teleport (a monster stood on the exit)
            }
        }
        else
        {
            Emit(new BattleResolved(1, 0) { Result = combatResult, Armies = savedArmies });
            // A record town's garrison hero who held it is a hero of its owner like any (009aae90 made him, his owner's
            // list and the town's garrison slot +0x3c hold him), so he stays with the town once it is kept.
            bool keepVirtualHero = virtualHero && pb.VirtualTown is { Owner: >= 0 } && pb.VirtualHeroDef == null
                && defHero!.Alive && PlayerByIndex(defHero.Owner) is { Alive: true } && VirtualHeroIsListed(defHero.Owner);
            if (defHero != null && (!virtualHero || keepVirtualHero))
            {
                // +500 only when the attacking hero is lost, not when he fled or surrendered (exe 004d99b0 via 00af3430).
                GainExperience(defHero, BattleExperience(defHero, ExpFor(attackerBefore, c.AttackerSurvivors), opponentHeroLost: !attRetreated, 1),
                    modifiersApplied: true);
                var lost = KillList(c.Kills, 0, Killed(attackerBefore, c.AttackerSurvivors));
                if (rewards)
                {
                    NecromancyRaise(defHero, lost.Where(k => !k.Copy).Select(k => (k.Creature, k.Count)));
                    SpoilsOfWar(defHero, lost);
                    ApplyPendingTeleport(defHero);   // 00af3670, the winner whichever side he fought on
                }
            }
            if (pb.DefenderObject >= 0 && O(pb.DefenderObject).Kind != ObjectKind.Town)
            {
                var os = S.Obj(pb.DefenderObject);
                if (IsArmyHolder(O(pb.DefenderObject)) && os.Owner >= 0 && os.Guards.Count == 0) SetArmy(os.Army, c.DefenderSurvivors, c.DefenderOutcome);   // the generic write-back on the stack objects (004e1880 / 004dc920)
                else os.Guards = c.DefenderSurvivors.Select(a => new Stack(a.Creature, a.Count)).ToList();
                // 00af6680 (00af6aaf): a winning map monster with no living stack (IAdvMapGuarded vf 0 = 004eeb70 false) is
                // removed (vf 0xc) and checker slot 15 runs with no hero; one with creatures left only has its IAdvMapMonster
                // vf 0x18 (004ee580: clears monster +0xf8) run.
                if (O(pb.DefenderObject).Kind == ObjectKind.Monster && !os.Guards.Any(g => g.Count > 0))
                {
                    RemoveObject(pb.DefenderObject);
                    ObjEventNeutralsDefeated(null);
                }
            }
            else if (pb.DefenderObject >= 0 && S.Town(pb.DefenderObject) is { } t && defHero == null)
            {
                SaveArrangement(t.Placements, GarrisonBattleWriteBack(t, () => SetArmy(t.Garrison, c.DefenderSurvivors, c.DefenderOutcome)), c.DefenderOutcome, town: true);
            }
            if (pb.VirtualTown is { } keptTown)
            {
                // The record town stays its owner's, with its garrison hero (who joined his owner when the town was built:
                // VirtualHeroJoined). GAP: a record hero the database lacks (PendingBattle.VirtualHeroDef) or one his
                // owner's full hero list did not take (004fea50) is dropped with the battle.
                if (defHero == null) SaveArrangement(keptTown.Placements, GarrisonBattleWriteBack(keptTown, () => SetArmy(keptTown.Garrison, c.DefenderSurvivors, c.DefenderOutcome)), c.DefenderOutcome, town: true);
                KeepVirtualTown(pb, keptTown);
                if (keepVirtualHero && keptTown.Unplaced) KeepVirtualHero(defHero!, keptTown);
            }
            var winner = virtualHero ? null : defHero;
            if (attRetreated) RetreatHero(att, surrender, c.AttackerSurvivors, winner);
            else
            {
                if (winner != null) LootDefeatedHero(winner, att);   // 00af64b0 case 1 → 00af60c0
                BattleDeath(att, winner);
            }
        }
        // 00af6680 (00af69a3..00af69d1): when CCombat +0xf5 is set (the winning side's army is defeated as well — a
        // mutual destruction) and the winning side has a hero (side vf 0xc), the rewards 00af5b80 (No Rest for the Wicked,
        // necromancy, Spoils of War, kill counters) and the winner's side vf 0x1c are skipped and the hero goes through
        // world vf 0xf8 = 00996900(hero, 0): the flee path (player vf 0x140), with no opponent; the experience
        // (hero vf 0x198, 00af6a2f) follows in both cases. GAP-details: the exe sends him away before the loser's part
        // (00af64b0) and the captures; ours after them.
        var defeatedWinner = !c.WinnerDefeated ? null : attackerWon ? att : virtualHero ? null : defHero;
        if (defeatedWinner is { Alive: true }) RetreatHero(defeatedWinner, surrender: false, new List<ArmySlot>(), null);
        return null;
    }

    /// <summary>
    /// The end of a Sphinx's mirror battle (00af6680). The defender side holds the Sphinx (side vf 0x20 = +0x60, set by
    /// 004db630), so: no experience for anyone (00af3430 returns 0 when either side's vf 0x20 is set) and no artifact loot
    /// (00af64b0 case 1 needs both clear); the side holding the Sphinx is skipped as winner and as loser. A won battle
    /// still runs the winner's rewards 00af5b80 for the hero (kill counters 00af2740, necromancy 00af5460) over the
    /// copy's losses; the copy itself (the same adventure hero) is left alone. A lost battle runs CFinishCombat 00af64b0
    /// for the hero with the copy's combat hero — the same adventure hero — as the winner: 00af5dd0 tells his allies he
    /// won and lost against himself, then death (world vf 0xf4), flight (vf 0xf8) or surrender (vf 0xfc, no ransom: the
    /// winning side has no player, side vf 4). The Sphinx's used flag (009cb000, guarded vf 0xc) is not reached.
    /// </summary>
    void ResolveMirrorBattle(ResolveBattleCmd c, PendingBattle pb, HeroState att, bool attackerWon, bool retreat, bool surrender)
    {
        var attackerBefore = att.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList();
        var (combatResult, savedArmies) = SavedCombatRecord(c, pb, att, null, attackerBefore);
        SaveArrangement(att.Placements, SetArmy(att.Army, c.AttackerSurvivors, c.AttackerOutcome), c.AttackerOutcome, town: false);
        ClearBattleBonuses(att);
        if (attackerWon)
        {
            Emit(new BattleResolved(0, 0) { Result = combatResult, Armies = savedArmies });
            var killed = pb.DefenderArmy.GroupBy(s => s.Creature)
                .Select(g => (g.Key, g.Sum(s => s.Count) - c.DefenderSurvivors.Where(a => a.Creature == g.Key).Sum(a => a.Count))).ToList();
            AddKills(att, killed);
            var lost = KillList(c.Kills, 1, killed);
            NecromancyRaise(att, lost.Where(k => !k.Copy).Select(k => (k.Creature, k.Count)));
            SpoilsOfWar(att, lost);
            WarpathMovement(att);   // as any won battle
            return;
        }
        Emit(new BattleResolved(1, 0) { Result = combatResult, Armies = savedArmies });
        AnnounceCombat(att, att, true);
        AnnounceCombat(att, att, false);
        if (retreat) RetreatHero(att, surrender, c.AttackerSurvivors, att, ransom: false);
        else
        {
            BattleDeath(att, att);
        }
    }

    /// <summary>
    /// The saved-combat record the exe makes when a battle ends (FUN_00996d50, read by the GetSavedCombat*
    /// script functions): the result (engine 1 win → COMBAT_RESULT_WIN, 2 surrender → 3, 3 retreat → 2) and
    /// the winner's then the loser's army (FUN_00996ac0: owner, hero, stacks with their start count and
    /// losses; the loser of a win or a surrender is recorded with every creature dead).
    /// </summary>
    (int Result, List<BattleSideRecord> Armies) SavedCombatRecord(ResolveBattleCmd c, PendingBattle pb, HeroState att,
        HeroState? defHero, List<Stack> attackerBefore)
    {
        int result = c.EndReason switch { "fled" => 2, "surrender" => 3, _ => 1 };
        int defOwner = defHero?.Owner ?? pb.VirtualTown?.Owner ?? (pb.DefenderObject >= 0 && S.Town(pb.DefenderObject) is { } town ? town.Owner : -1);
        BattleSideRecord Side(int owner, HeroState? hero, List<Stack> before, List<ArmySlot> survivors, bool allDied)
        {
            var left = survivors.GroupBy(s => s.Creature).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));
            var stacks = new List<BattleStackRecord>();
            foreach (var s in before.Where(s => s.Count > 0))
            {
                int alive = Math.Min(s.Count, left.GetValueOrDefault(s.Creature));
                left[s.Creature] = left.GetValueOrDefault(s.Creature) - alive;
                stacks.Add(new BattleStackRecord(s.Creature, s.Count, allDied ? s.Count : s.Count - alive));
            }
            return new BattleSideRecord(owner < 0 ? 0 : owner + 1, hero?.DefId ?? "", stacks);
        }
        bool loserAllDied = result is 1 or 3;
        var attSide = (Owner: att.Owner, Hero: (HeroState?)att, Before: attackerBefore, Survivors: c.AttackerSurvivors);
        var defSide = (Owner: defOwner, Hero: defHero, Before: pb.DefenderArmy, Survivors: c.DefenderSurvivors);
        var (w, l) = c.WinnerSide == 0 ? (attSide, defSide) : (defSide, attSide);
        return (result, new List<BattleSideRecord>
        {
            Side(w.Owner, w.Hero, w.Before, w.Survivors, allDied: false),
            Side(l.Owner, l.Hero, l.Before, l.Survivors, allDied: loserAllDied),
        });
    }
}
