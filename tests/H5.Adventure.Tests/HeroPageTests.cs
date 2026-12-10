using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The spell book page a hero keeps (CSetHeroPageCmd 00e0d82c, execute 00426a20 → IHero vf 0x120 = 00b5aa40 / vf 0x124 =
/// 00b5ad40): world state, saved with the game, posted by the combat book while the battle is pending.
/// </summary>
[Collection("adv")]
public class HeroPageTests(Fixture f)
{
    static AdvResult Do(Engine.Adventure g, AdvCommand c, int? player = null) => g.Apply(c with { Player = player ?? g.Current.Index });

    [Fact]
    public void ThePageIsHeroStateSavedAndEmptyAtFirst()
    {
        var g = f.NewGame("A2M1");
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        // The hero constructor (00b58950): bookmark 0, an empty vector; neither is written to the save while so.
        Assert.Equal(0, h.SpellBookmark);
        Assert.Null(h.SpellBookFirst);
        Assert.DoesNotContain("SpellBook", g.S.Serialize());

        var first = new[] { 0, 0, 0, 6, 0, 0, 0 };
        var r = Do(g, new SetHeroPageCmd(h.Id, 3, first));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(3, h.SpellBookmark);
        Assert.Equal(first, h.SpellBookFirst);

        var back = AdvState.Deserialize(g.S.Serialize()).Hero(h.Id)!;
        Assert.Equal(3, back.SpellBookmark);
        Assert.Equal(first, back.SpellBookFirst);
    }

    [Fact]
    public void OnlyTheOwnerOrTheBattleSideSetsItAndAPendingBattleDoesNotBlockIt()
    {
        var g = f.NewGame("A2M1");
        var mine = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var other = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner >= 0 && x.Owner != g.Current.Index);
        if (other != null) Assert.False(Do(g, new SetHeroPageCmd(other.Id, 2, Array.Empty<int>())).Ok);
        Assert.False(Do(g, new SetHeroPageCmd(mine.Id, 7, Array.Empty<int>())).Ok);

        g.S.Battle = new PendingBattle { AttackerHero = mine.Id, DefenderHero = other?.Id ?? -1 };
        Assert.False(Do(g, new EndTurnCmd()).Ok);
        Assert.True(Do(g, new SetHeroPageCmd(mine.Id, 4, new[] { 0, 0, 0, 0, 12, 0, 0 })).Ok);
        Assert.Equal(4, mine.SpellBookmark);
        // A hot-seat defender's book closes on the attacker's turn.
        if (other != null)
        {
            Assert.True(Do(g, new SetHeroPageCmd(other.Id, 2, Array.Empty<int>())).Ok);
            Assert.Equal(2, other.SpellBookmark);
            Assert.Null(other.SpellBookFirst);
        }
        g.S.Battle = null;
    }
}
