using H5.Core.Data;

namespace H5.Combat.Tests;

// The combat hero's spell list is the adventure hero's book (H5_Game.exe vf 0x248 = 00bc1fa0 → CHero vf 0xcc = 00b5aa20,
// hero +0x1e0), worn-artifact entries included (docs/rules/audit/combat_book_spells.md).
[Collection("game")]
public class AuditBookSpellTests(GameDataFixture f)
{
    static Battle Started(GameDataFixture f, ulong seed)
    {
        var s = BattleSetup.CreateDuel(f.Db, 12, 3, seed, skipTactics: true, arena: "Grass_Big_01");
        var battle = new Battle(f.Db, s);
        battle.Begin();
        return battle;
    }

    /// <summary>
    /// Ring of Unsummoning (00ca7e40 case 0x5d) puts SPELL_ABILITY_UNSUMMON (0x42) in the book (00b541f0); 0097c320 case
    /// 0x42 offers it while the opposing army has a summoned stack, 00984a00 case 0x42 deals Banish's damage. It is a hero
    /// ability (school SPECIAL, FUN_00a34610), not a spell of the spell book.
    /// </summary>
    [StockFact]
    public void RingOfUnsummoningEntryGivesBanishWithoutThePerk()
    {
        var b = Started(f, 2);
        var h = b.State.Heroes[0];
        h.Perks.Remove(Sk.Banish);
        var summoned = BattleSetup.AddCreature(f.Db, b.State, 1, "CREATURE_PEASANT", 500, new Cell(11, 9), summoned: true);
        Assert.DoesNotContain(b.HeroAbilities(h), a => a.Id == "BANISH");
        h.Spells.Add("SPELL_ABILITY_UNSUMMON");
        Assert.Contains(b.HeroAbilities(h), a => a.Id == "BANISH");
        Assert.DoesNotContain("SPELL_ABILITY_UNSUMMON", b.HeroSpells(h));
        int hp = summoned.TotalHealth;
        b.State.Active = Actor.Hero(0);
        var r = b.Apply(new UseAbilityCmd(Actor.Hero(0), "BANISH") { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(hp - (10 * h.Level + 10 * (int)h.SkillLevel(Sk.Summoning)), summoned.TotalHealth);
    }

    /// <summary>
    /// A worn artifact's spell is re-derived like any book entry: 00b5a410 runs 00b53b10 after 00b541f0, and every entry with
    /// an artifact passes vf 0x158 (00b526f0) into 00b4bb40 — the mass version with its Master perk (00a33cf0 / 00a33eb0).
    /// </summary>
    [Fact]
    public void ArtifactBookSpellGetsItsMassVersion()
    {
        var b = Started(f, 3);
        var h = b.State.Heroes[0];
        h.Spells = new() { "SPELL_BLESS" };
        h.Perks.Remove(Sk.MasterBlessing);
        Assert.DoesNotContain("SPELL_MASS_BLESS", b.HeroSpells(h));
        h.Perks.Add(Sk.MasterBlessing);
        Assert.Contains("SPELL_MASS_BLESS", b.HeroSpells(h));
    }

    /// <summary>
    /// A wand entry (artifact with a charge object, FUN_00a34490) is castable while the charge object has a charge
    /// (vf 0x220 = 00bc0030 → FUN_00ca62e0) and the cast spends a charge, not mana (vf 0x224 = 00bbf610 → FUN_00ca62f0).
    /// </summary>
    [Fact]
    public void WandEntrySpendsAChargeInsteadOfMana()
    {
        var b = Started(f, 4);
        var h = b.State.Heroes[0];
        h.Spells = new();
        h.Wands = new() { new SpellCharge { Spell = "SPELL_MAGIC_ARROW", Charges = 1 } };
        Assert.Contains("SPELL_MAGIC_ARROW", b.HeroSpells(h));
        var enemy = b.State.Units.First(u => u.Alive && b.Controller(u) == 1);
        b.State.Active = Actor.Hero(0);
        int mana = h.Mana;
        var r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_MAGIC_ARROW", enemy.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(mana, h.Mana);
        Assert.Equal(0, h.Wands[0].Charges);
        Assert.DoesNotContain("SPELL_MAGIC_ARROW", b.HeroSpells(h));
    }

    /// <summary>
    /// A wand of a spell the hero also knows is a second book entry (00b56cd0: 00b541f0 â†’ FUN_00ca6550 after the rebuild),
    /// tested (vf 0x220 = 00bc0030) and paid (vf 0x224 = 00bbf610) on its own: the mana entry needs the mana, the wand
    /// entry a charge â€” so with no mana the wand entry is still castable, and either entry can be picked.
    /// </summary>
    [Fact]
    public void WandOfAKnownSpellIsASecondEntry()
    {
        var b = Started(f, 4);
        var h = b.State.Heroes[0];
        h.Spells = new() { "SPELL_MAGIC_ARROW" };
        h.Wands = new() { new SpellCharge { Spell = "SPELL_MAGIC_ARROW", Charges = 2 } };
        var enemy = b.State.Units.First(u => u.Alive && b.Controller(u) == 1);
        b.State.Active = Actor.Hero(0);
        h.Mana = 100;
        var opts = b.GetLegalActions()!.Spells.Where(o => o.Spell == "SPELL_MAGIC_ARROW").ToList();
        Assert.Equal(new[] { false, true }, opts.Select(o => o.Wand));
        Assert.Equal(0, opts[1].ManaCost);
        // The mana entry: mana spent, the charges kept.
        var r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_MAGIC_ARROW", enemy.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.True(h.Mana < 100);
        Assert.Equal(2, h.Wands[0].Charges);
        // The wand entry with no mana left.
        b.State.Active = Actor.Hero(0);
        h.Mana = 0;
        opts = b.GetLegalActions()!.Spells.Where(o => o.Spell == "SPELL_MAGIC_ARROW").ToList();
        Assert.Single(opts);
        Assert.True(opts[0].Wand);
        Assert.False(b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_MAGIC_ARROW", enemy.Id) { Side = 0 }).Ok);
        r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_MAGIC_ARROW", enemy.Id) { Side = 0, Wand = true });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(0, h.Mana);
        Assert.Equal(1, h.Wands[0].Charges);
    }
    /// <summary>
    /// Master of Ice's freeze (004e6600, 004e66b2..004e672a): effect 0xc9 for FISTP(chop) of 00a2d700 ·
    /// EmpoweredIceFreezeDuration / n ticks — whole ticks, so the duration in turns is ticks / turn length.
    /// </summary>
    [Fact]
    public void MasterOfIceFreezesForWholeTicks()
    {
        var b = Started(f, 4);
        var h = b.State.Heroes[0];
        h.Perks.Add(Sk.MasterIce);
        h.Spells = new() { "SPELL_ICE_BOLT" };
        h.Mana = 999;
        var enemy = b.State.Units.First(u => u.Alive && b.Controller(u) == 1 && !u.IsWarMachine);
        enemy.Count = 5000;
        b.State.Active = Actor.Hero(0);
        var r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_ICE_BOLT", enemy.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        var fr = enemy.GetEffect(Fx.Frozen);
        Assert.NotNull(fr);
        float len = (float)b.SpellTurnLength();
        int ticks = (int)Math.Truncate((double)len * (float)b.Db.Stats.Get("combat/HeroSkills/EmpoweredIceFreezeDuration", 0.3));
        Assert.Equal((double)(float)(ticks / len), fr!.Remaining, 6);
    }
    /// <summary>
    /// 004e6600 returns before the freeze when the damage handed to it is below 1 (Ice Bolt's 0097dee2 skips a total of 0
    /// altogether): a bolt that deals nothing does not freeze.
    /// </summary>
    [Fact]
    public void MasterOfIceNeedsDamage()
    {
        var b = Started(f, 4);
        var h = b.State.Heroes[0];
        h.Perks.Add(Sk.MasterIce);
        h.Spells = new() { "SPELL_ICE_BOLT" };
        h.Mana = 999;
        var enemy = b.State.Units.First(u => u.Alive && b.Controller(u) == 1 && !u.IsWarMachine);
        enemy.Count = 5000;
        enemy.Abilities.AddRange(new[] { Ab.MagicProof25, Ab.MagicProof50, Ab.MagicProof75 });
        enemy.Abilities.Sort(StringComparer.Ordinal);
        h.SpellPower = 0;
        h.Skills.Clear();
        h.Perks.Clear();
        h.Perks.Add(Sk.MasterIce);
        enemy.Effects.Add(new Effect { Id = Fx.RuneDragonform, Remaining = 5 });
        b.State.Heroes[1].Perks.AddRange(new[] { Sk.Protection, Sk.SapMagic, Sk.Boneward });
        b.State.Heroes[1].SetPieces[Specials.Dwarven] = 2;
        int count = enemy.Count, top = enemy.TopHealth;
        b.State.Active = Actor.Hero(0);
        var r = b.Apply(new CastSpellCmd(Actor.Hero(0), "SPELL_ICE_BOLT", enemy.Id) { Side = 0 });
        Assert.True(r.Ok, r.Error);
        Assert.Equal((count, top), (enemy.Count, enemy.TopHealth));
        Assert.Null(enemy.GetEffect(Fx.Frozen));
    }
}
