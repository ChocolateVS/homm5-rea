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
}
