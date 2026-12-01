using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>Engine findings of the combat UI end-to-end check (docs/rules/audit/ui_e2e_check.md).</summary>
[Collection("game")]
public class UiE2eFindingsTests(GameDataFixture f)
{
    [Fact]
    public void CreatureAbilityEntriesAreNotCastableSpells()   // FUN_00a34610: school SPECIAL entries are abilities
    {
        // The Royal Griffin's spell list holds SPELL_ABILITY_BATTLE_DIVE; it is the Battle Dive ability, not a spell
        // that puts an effect on a target.
        var b = f.Duel("CREATURE_ROYAL_GRIFFIN", 5, "CREATURE_PEASANT", 100, 1, new Cell(1, 4), new Cell(10, 5));
        b.Begin();
        var g = b.State.Units[0];
        Assert.Contains(g.Spells, k => k.Spell == "SPELL_ABILITY_BATTLE_DIVE");
        b.State.Active = g.Id;
        var la = b.GetLegalActions()!;
        Assert.DoesNotContain(la.Spells, s => s.Spell.StartsWith("SPELL_ABILITY_"));
        Assert.Contains(la.Abilities, a => a.Ability == "ABILITY_BATTLE_DIVE");
        var r = b.Apply(new CastSpellCmd(g.Id, "SPELL_ABILITY_BATTLE_DIVE", b.State.Units[1].Id) { Side = 0 });
        Assert.False(r.Ok);
    }
    [Fact]
    public void AnAbilityCannotTargetItsOwnUser()   // FUN_00982010 0098247f: ability entry, caster == target → false
    {
        var b = f.Duel("CREATURE_PALADIN", 5, "CREATURE_PEASANT", 100, 1, new Cell(1, 4), new Cell(10, 5));
        b.Begin();
        var p = b.State.Units[0];
        b.State.Active = p.Id;
        p.TopHealth = 1;
        Assert.False(b.Apply(new UseAbilityCmd(p.Id, Ab.LayHands, p.Id) { Side = 0 }).Ok);
        Assert.DoesNotContain(p.Id, b.GetLegalActions()!.Abilities.Find(a => a.Ability == Ab.LayHands)!.Targets);
    }
    [Fact]
    public void ImbueArrowTakesEveryAimedNonFriendlySpell()   // FUN_00a34a50(0x3e, spell)
    {
        bool I(string id) => Battle.Imbuable(f.Db.Spell(id)!);
        Assert.True(I("SPELL_MAGIC_ARROW"));
        Assert.True(I("SPELL_FIREBALL"));          // area, hostile
        Assert.True(I("SPELL_SLOW"));              // dark, hostile
        Assert.False(I("SPELL_BLESS"));            // friendly
        Assert.False(I("SPELL_LAND_MINE"));        // 0x26
        Assert.False(I("SPELL_ARCANE_CRYSTAL"));   // 0x11a
        Assert.False(I("SPELL_ARMAGEDDON"));       // not aimed
    }

    (Battle b, Unit a, Unit t) HeroDuel(string mine, string theirs, Cell posA, Cell posB)
    {
        var s = BattleSetup.Create(f.Db,
            new ArmySetup { Hero = f.Db.DuelPresets[0].Hero, Army = new() { new ArmySlot(mine, 10) } },
            new ArmySetup { Hero = f.Db.DuelPresets[3].Hero, Army = new() { new ArmySlot(theirs, 10) } },
            7, skipTactics: true, arena: "Grass_Big_01");
        foreach (var h in s.Heroes) { h.Specialization = ""; h.Artifacts.Clear(); h.Perks.Clear(); }
        foreach (var u in s.Units.Where(u => u.IsWarMachine).ToList()) s.Units.Remove(u);
        var a = s.Units.First(u => u.Side == 0 && u.CreatureId == mine);
        var t = s.Units.First(u => u.Side == 1 && u.CreatureId == theirs);
        a.Pos = a.StartPos = posA;
        t.Pos = t.StartPos = posB;
        return (new Battle(f.Db, s), a, t);
    }

    // 0097c320 case 0x3e: Imbue Arrow is offered while an entry is castable now (vf 0x220) and imbuable (FUN_00a34a50);
    // no once-per-turn limit and the spell already imbued stays in the list (the engine had both).
    [Fact]
    public void ImbueArrowOffersEveryCastableImbuableEntry()
    {
        var (b, _, _) = HeroDuel("CREATURE_PEASANT", "CREATURE_PEASANT", new Cell(1, 1), new Cell(14, 10));
        var h = b.State.Heroes[0];
        h.Perks.Add(Sk.ImbueArrow);
        h.Spells = new() { "SPELL_MAGIC_ARROW", "SPELL_FIREBALL", "SPELL_BLESS" };
        h.Mana = h.MaxMana = 100;
        b.Begin();
        b.State.Active = Actor.Hero(0);
        Assert.True(b.Apply(new UseAbilityCmd(Actor.Hero(0), "IMBUE_ARROW:SPELL_MAGIC_ARROW") { Side = 0 }).Ok);
        b.State.Active = Actor.Hero(0);
        var offered = b.HeroAbilities(h).Select(a => a.Id).Where(id => id.StartsWith("IMBUE_ARROW:")).ToList();
        Assert.Equal(new[] { "IMBUE_ARROW:SPELL_MAGIC_ARROW", "IMBUE_ARROW:SPELL_FIREBALL" }, offered);
        Assert.True(b.Apply(new UseAbilityCmd(Actor.Hero(0), "IMBUE_ARROW:SPELL_FIREBALL") { Side = 0 }).Ok);
        // No entry castable (no mana): nothing offered.
        h.Mana = 0;
        Assert.DoesNotContain(b.HeroAbilities(h), a => a.Id.StartsWith("IMBUE_ARROW:"));
    }

    // FUN_0097ea20: the imbued cast is aimed at the struck stack's vf 0x40 cell (FUN_00a6a040), its footprint's maximum
    // corner — for a 2×2 stack Pos + (1, 1).
    [Fact]
    public void ImbuedCastAimsAtTheBigStacksStoredCell()
    {
        var (b, _, t) = HeroDuel("CREATURE_PEASANT", "CREATURE_GRIFFIN", new Cell(1, 1), new Cell(10, 4));
        Assert.Equal(2, t.Size);
        var h = b.State.Heroes[0];
        h.Perks.Add(Sk.ImbueArrow);
        h.Spells = new() { "SPELL_FIREBALL" };
        h.Mana = h.MaxMana = 100;
        h.ImbuedSpell = "SPELL_FIREBALL";
        b.Begin();
        b.State.Active = Actor.Hero(0);
        var r = b.Apply(new HeroAttackCmd(t.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        var cast = r.Events.OfType<SpellCast>().Single(c => c.Spell == "SPELL_FIREBALL");
        Assert.Equal(new Cell(11, 5), cast.Cell);
    }

    // Unit vf 0x20 (FUN_00a69f00, field −0x7c) is the time the stack's last action ends: for corpses, the one that died
    // last. Guardian Angel (FUN_00988860's caller) takes the largest — the last stack to die, not the strongest.
    [Fact]
    public void GuardianAngelRaisesTheStackThatDiedLast()
    {
        var (b, peasants, _) = HeroDuel("CREATURE_PEASANT", "CREATURE_PEASANT", new Cell(1, 1), new Cell(14, 10));
        var angels = BattleSetup.AddCreature(f.Db, b.State, 0, "CREATURE_ANGEL", 5, new Cell(1, 5), summoned: false);
        b.State.Heroes[0].Perks.Add(Sk.GuardianAngel);
        b.Begin();
        b.Kill(angels, Actor.Hero(1));
        Assert.False(angels.Alive);
        b.Kill(peasants, Actor.Hero(1));
        Assert.True(angels.DiedOrder < peasants.DiedOrder);
        Assert.True(peasants.Alive);
        Assert.False(angels.Alive);
    }

    // The death routine FUN_00a6fa50 raises vf 0x20 (+0x38) only to the hit time; the "death" clip's end goes to +0x70.
    // Stacks killed by one blow tie, and the picker (strictly larger replaces) keeps the first in list order.
    [Fact]
    public void StacksKilledByOneBlowTieAndTheFirstInListOrderIsRaised()
    {
        var (b, peasants, _) = HeroDuel("CREATURE_PEASANT", "CREATURE_PEASANT", new Cell(1, 1), new Cell(14, 10));
        var angels = BattleSetup.AddCreature(f.Db, b.State, 0, "CREATURE_ANGEL", 5, new Cell(1, 5), summoned: false);
        b.State.Heroes[0].Perks.Add(Sk.GuardianAngel);
        b.Begin();
        b.BeginMoment();
        b.Kill(peasants, Actor.Hero(1));
        b.Kill(angels, Actor.Hero(1));
        b.EndMoment();
        Assert.Equal(peasants.DiedOrder, angels.DiedOrder);
        Assert.True(peasants.Alive);   // listed before the angels; the old death counter raised the angels
        Assert.False(angels.Alive);
    }
}
