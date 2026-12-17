using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// Sylvan Avenger's Guild (UI/FavoredEnemy, CFavoredEnemyScreen@NUI vtable 0xe2c9a4; enter_special →
/// FUN_00618ff0 → FUN_00647c80). UpperPanel = the garrison hero, LowerPanel = the visiting hero (panel controller
/// vtable 0xe2c928). Panel refresh FUN_00647cb0: HeroIcon = the hero's face (hidden without a hero); slots ud1..ud4
/// are shown for the entries of the panel's list; Up/Down are enabled when cycling (FUN_00647ae0) changes the slot,
/// otherwise the icon is hidden as well (FUN_0063e9a0); an empty slot hides its icon; a creature shows its icon with
/// TTFavoredEnemy listing the creature and its upgrades (creature1..). Cycling walks the candidates ("" and every
/// creature, FUN_00648990, wrapping, FUN_00648a30) until the strict list check 009a8d30 passes. ok / close /
/// timeout_forced_close (FUN_00647c40) commit both panels (FUN_00647bb0: a hero, a non-empty list passing the strict
/// check → <see cref="SetFavoriteEnemiesCmd"/>) and close.
/// </summary>
public sealed partial class FavoredEnemyScreen : TownSubScreen
{
    const string Dir = "UI/FavoredEnemy/";
    static readonly string[] Panels = { "UpperPanel", "LowerPanel" };
    readonly List<string>?[] _lists = new List<string>?[2];
    readonly HeroState?[] _heroes = new HeroState?[2];
    List<string>? _candidates;
    bool _committed;

    public FavoredEnemyScreen(TownScreen owner) : base(owner, "UI/FavoredEnemy.(WindowScreen).xdb")
    {
        _heroes[0] = owner.GarrisonHero();
        _heroes[1] = owner.VisitingHero();
        for (int p = 0; p < 2; p++)
        {
            if (_heroes[p] is not { } h) continue;
            // Panel ctor 006482c0: the list (+8) is the hero's favoured-enemy object (hero vf 0x25c) list (vf 4,
            // assigned 007310b0) resized (005d4d30) to its count (vf 0x14), new entries 0 (empty).
            var l = h.FavoriteEnemies.ToList();
            int max = H5.Adventure.Engine.Adventure.FavoriteEnemiesMax(h);
            while (l.Count < max) l.Add("");
            if (l.Count > max) l.RemoveRange(max, l.Count - max);
            _lists[p] = l;
        }
        for (int p = 0; p < 2; p++)
            for (int i = 0; i < 4; i++)
            {
                int panel = p, slot = i;
                // Slot binder 0063eea0 / 0063f100: "Up" (+8) passes 1 → 00648a30 steps back, "Down" (+0xc) 0 → forward.
                if (Ui.Find($"{Panels[p]}/ud{i + 1}/Up") is { } up) up.Clicked += _ => Cycle(panel, slot, back: true);
                if (Ui.Find($"{Panels[p]}/ud{i + 1}/Down") is { } dn) dn.Clicked += _ => Cycle(panel, slot, back: false);
            }
        // FUN_00648000: ok, close and timeout_forced_close all run FUN_00647c40 (commit both panels, close).
        foreach (var m in new[] { "ok", "close", "timeout_forced_close" }) Ui.Bus.On(m, () => { Commit(); Close(); });
    }

    public static bool CanOpen(TownScreen owner) =>
        owner.Town.Type == "TOWN_PRESERVE" && owner.Town.Level(H5.Adventure.Engine.Adventure.AvengersGuild) > 0;

    H5.Adventure.Engine.Adventure Game => Owner.Session.Game;

    /// <summary>
    /// Candidates (FUN_00648990, built once): every id of the stock creature table, 0 (CREATURE_UNKNOWN = the empty
    /// entry) included, sorted (std::sort 009ab910) by comparator 006477e0 on the records (00ada2a0): town +0x98 in the
    /// order of 00647770 (00af1150 mode 1: TOWN_NO_TYPE, TOWN_HEAVEN … TOWN_STRONGHOLD), then tier +0x8c ascending,
    /// then the base creatures (+0x100 BaseCreature = 0) before the upgrades. The empty entry sorts by its record
    /// (Creatures/None.xdb: TOWN_HEAVEN, tier 1, no base) among the Haven tier-1 bases. TODO(exe): the order of
    /// equal keys (two upgrades of a tier, the empty entry and the Peasant) is std::sort's and not reproduced: here by id.
    /// </summary>
    List<string> Candidates()
    {
        if (_candidates != null) return _candidates;
        var recs = Game.Core.Creatures.Values.Where(c => c.Stock && c.Number > 0)
            .Select(c => (Id: c.Id, c.Number, c.Town, c.Tier, Base: c.BaseCreature is { Length: > 0 } b && b != "CREATURE_UNKNOWN"))
            .ToList();
        var none = Game.Core.Creatures.GetValueOrDefault("CREATURE_UNKNOWN");
        recs.Add(("", 0, none?.Town ?? "TOWN_HEAVEN", none?.Tier ?? 1, false));
        static int TownRank(string t) => t == "TOWN_NO_TYPE" ? 0 : Array.IndexOf(TownOrder, t) is var i and >= 0 ? i + 1 : int.MaxValue;
        return _candidates = recs.OrderBy(r => TownRank(r.Town)).ThenBy(r => r.Tier).ThenBy(r => r.Base).ThenBy(r => r.Number)
            .Select(r => r.Id).ToList();
    }

    static readonly string[] TownOrder =
        { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    /// <summary>FUN_00647ae0: step through the candidates from the current entry until the strict check passes.</summary>
    string Next(int panel, int slot, bool back)
    {
        var list = _lists[panel]!;
        var h = _heroes[panel]!;
        var cand = Candidates();
        string start = list[slot];
        int idx = cand.IndexOf(start);
        if (idx < 0) return start;
        var trial = list.ToList();
        for (int k = 1; k < cand.Count; k++)
        {
            string c = cand[((idx + (back ? -k : k)) % cand.Count + cand.Count) % cand.Count];
            trial[slot] = c;
            if (Game.CheckFavoriteEnemies(h, trial, strict: true)) return c;
        }
        return start;
    }

    void Cycle(int panel, int slot, bool back)
    {
        if (_lists[panel] is not { } list || slot >= list.Count) return;
        list[slot] = Next(panel, slot, back);
        Refresh();
    }

    void Commit()
    {
        if (_committed) return;
        _committed = true;
        for (int p = 0; p < 2; p++)
            if (_heroes[p] is { } h && _lists[p] is { Count: > 0 } l && Game.CheckFavoriteEnemies(h, l.ToList(), strict: true))
                Owner.Session.Apply(new SetFavoriteEnemiesCmd(h.Id, l.ToList()) { Player = Me.Index });
    }

    public override void Refresh()
    {
        base.Refresh();
        for (int p = 0; p < 2; p++)
        {
            var h = _heroes[p];
            if (Ui.Find($"{Panels[p]}/HeroIcon") is { } icon)
            {
                icon.Visible = h != null;
                if (h != null)
                {
                    TownUi.SetPicture(icon, TownUi.HeroFace(h, large: false));
                    // 00647cb0 (at 00647d49): the icon's clicking tooltip is the hero's own record (hero vf 0x24(0, hero vf 0)),
                    // the map's hero window; the hover text stays the data's HeroIconTooltip ("<value=val>" is never filled).
                    var hero = h;
                    ClickingTooltip.SetPaged(icon, full => H5Reborn.Interaction.AdvTooltip.OwnObjectWindow(Owner.Adv, hero, null, full));
                }
            }
            var list = _lists[p];
            for (int i = 0; i < 4; i++)
            {
                string slot = $"{Panels[p]}/ud{i + 1}";
                bool shown = list != null && i < list.Count;
                foreach (var b in new[] { "Up", "Down" }) Ui.SetVisible($"{slot}/{b}", shown);
                ShowIcon(slot, false);
                if (!shown) continue;
                bool can = Next(p, i, back: true) != list![i];
                foreach (var b in new[] { "Up", "Down" })
                    if (Ui.Find($"{slot}/{b}") is { } bn) bn.Enabled = can;
                if (!can || list[i].Length == 0) continue;
                ShowIcon(slot, true);
                TownUi.SetPicture(Ui.Find($"{slot}/self/icon"), TownUi.CreatureIcon(list[i]));
                Ui.Find($"{slot}/self/button")?.SetTooltip(Tooltip(list[i]));
            }
        }
    }

    void ShowIcon(string slot, bool on)
    {
        foreach (var n in new[] { "icon", "background", "button" }) Ui.SetVisible($"{slot}/self/{n}", on);
    }

    /// <summary>TTFavoredEnemy with creature1.. = the creature and its upgrades (FUN_00648900, creature +0x104).</summary>
    string Tooltip(string creature)
    {
        var names = new List<string> { creature };
        if (Game.Core.Creatures.TryGetValue(creature, out var c)) names.AddRange(c.Upgrades);
        string t = TownUi.Text(Dir + "TTFavoredEnemy.txt");
        for (int k = 0; k < 3; k++)
            t = t.Replace($"<value=creature{k + 1}>", k < names.Count && Game.Core.Creatures.TryGetValue(names[k], out var d) ? d.Name : "");
        return t;
    }
}
