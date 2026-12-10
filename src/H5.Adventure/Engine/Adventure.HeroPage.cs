using System.Collections.Generic;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// CSetHeroPageCmd (vtable 00e0d82c, made by 0067fc80 when the spell book closes with +0x244 set, 00683040; execute
/// 00426a20): IHero vf 0x120 = 00b5aa40 stores the bookmark (interface +0xa0) and vf 0x124 = 00b5ad40 the per-bookmark
/// first-spell indices (+0xa4, the book's +0x190 vector), each followed by the hero's change notice 0050c020. Both the
/// adventure book (IAdvMapHero vf 0x14) and the combat book (ICombatHero vf 0) post it to the world hero.
/// </summary>
public sealed record SetHeroPageCmd(int HeroId, int Bookmark, IReadOnlyList<int> First) : AdvCommand;

public sealed partial class Adventure
{
    /// <summary>The book's bookmark count (+0x190 holds one first-spell index per bookmark: Combat, Adventure, five schools;
    /// the non-hero casters clear it to 7 zeros, 0045c370).</summary>
    public const int BookBookmarks = 7;

    /// <summary>
    /// <see cref="SetHeroPageCmd"/>: the hero's book state is replaced. It changes nothing in play, so it is taken while a
    /// battle or a choice is pending (the combat book posts it during the battle) from the hero's owner, or from the side
    /// of the pending battle the hero fights on (a hot-seat defender closes his book on the attacker's turn).
    /// </summary>
    string? DoSetHeroPage(SetHeroPageCmd c)
    {
        var h = S.Hero(c.HeroId);
        if (h == null) return "no such hero";
        bool inBattle = S.Battle is { } pb && (pb.AttackerHero == h.Id || pb.DefenderHero == h.Id || (pb.DefenderObject >= 0 && h.InTown == pb.DefenderObject));
        if (h.Owner != c.Player && !inBattle) return "not your hero";
        if (c.Bookmark < 0 || c.Bookmark >= BookBookmarks || c.First.Count > BookBookmarks) return "bad book page";
        h.SpellBookmark = c.Bookmark;
        h.SpellBookFirst = c.First.Count == 0 ? null : new List<int>(c.First);
        return null;
    }
}
