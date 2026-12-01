using System.Reflection;
using H5.Core.Data;

namespace H5.Combat.Tests;

/// <summary>
/// Hero skill log entries (CCombatLogHeroUsesSkill, FUN_00c9b2a0) the engine now reports: Tap Runes (0041990f, damage = the
/// mana actually added, only when &gt; 0), Stunning Blow (008cfadf), Lucky Spells (00983b43), Consume Corpse (0097bbf8).
/// See docs/rules/AUDIT_COMBAT_UI.md "Hero skill / specialization entries".
/// </summary>
[Collection("game")]
public class CombatLogSkillTests(GameDataFixture f)
{
    static List<BattleEvent> Events(Battle b) =>
        (List<BattleEvent>)typeof(Battle).GetField("_ev", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(b)!;

    [Fact]
    public void TapRunesLogsTheManaActuallyAdded()
    {
        var b = f.Duel("CREATURE_FOOTMAN", 10, "CREATURE_PEASANT", 20);
        var h = b.State.Heroes[0];
        h.Perks.Add(Sk.TapRunes);
        h.MaxMana = 100;
        (h.Knowledge, h.Mana) = (7, 0);
        b.TapRunes(h);
        (h.Knowledge, h.Mana) = (7, 99);
        b.TapRunes(h);
        (h.Knowledge, h.Mana) = (7, 100);
        b.TapRunes(h);
        var logged = Events(b).OfType<AbilityTriggered>().Where(e => e.Ability == Sk.TapRunes).Select(e => e.Value).ToList();
        Assert.Equal(new[] { 3, 1 }, logged);
        Assert.Equal(100, h.Mana);
    }

    /// <summary>
    /// Leap's legal targets are the enemies its application check accepts (0097f610 case 0x140 → 00979930): a peasant
    /// next to the leaper (no jump above the minimum) and one out of jump range are left out, one in range stays.
    /// </summary>
    [Fact]
    public void LeapListsOnlyTheEnemiesItCanJumpAt()
    {
        var b = f.Duel("CREATURE_HORNED_LEAPER", 1, "CREATURE_PEASANT", 30, 1, new Cell(1, 1), new Cell(5, 4));
        b.State.Obstacles.Clear();
        var near = BattleSetup.AddCreature(b.Db, b.State, 1, "CREATURE_PEASANT", 5, new Cell(2, 1), summoned: false);
        var far = BattleSetup.AddCreature(b.Db, b.State, 1, "CREATURE_PEASANT", 5, new Cell(11, 9), summoned: false);
        b.Begin();
        var u = b.State.Units[0];
        b.State.Active = u.Id;
        var la = b.GetLegalActions()!;
        var leap = la.Abilities.Single(a => a.Ability == Ab.Leap);
        foreach (var e in b.State.Living.Where(x => x.Side == 1))
            Assert.Equal(b.ExeLeapLanding(u, e) != null, leap.Targets.Contains(e.Id));
        Assert.Contains(b.State.Units[1].Id, leap.Targets);
    }
}
