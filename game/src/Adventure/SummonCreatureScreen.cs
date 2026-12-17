using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// The Summon Creatures screen (ID_SUMMON_CREATURE_SCREEN 00fe2f94, class vtable 00e3ff3c, ctor 00785330 over the two-army
/// swap base 0064baf0; opened by CSummonCreatureScreenCommand 00785530 from the cast's CSummonCreaturesDialogLogEntry,
/// 005a5d90 case 0x31 → 00784ff0). UI/SummonCreature (CreatureSwap/Main): row 0 (armyholder0) the town's army
/// (<see cref="H5.Adventure.Engine.Adventure.SummonSourceArmy"/>), row 1 the caster's. The header is T_HEADER_FORMAT,
/// the view T_INFO with town_name (town vf 0x94) and mana (hero vf 4), refilled on every refresh (00784880 → 007847f0).
/// Moves inside a row rearrange as in the base screen; hero → town is refused (00784bb0); town → hero is a summon at once
/// (00784bb0): the largest n ≤ the stack whose cost (00864b30) the mana pays, one CSummonCreaturesCmd, the move cost
/// charged by the first summon of the screen only (+0x214, set by 00785bd0); nothing when no n is affordable.
/// Row icons: 0064a7e0 sets heroicon0 / heroicon1 to a row's hero face only (no town icon). Shift (vf 0x6c = 007850f0 →
/// controller 00785040): its can-split flag (+0x2c, vf 0xc 007845f0) is off only for hero → town, so that drag opens no
/// split window (refused as without Shift); town → hero is the summon split (<see cref="OpenSummonSplit"/>).
/// </summary>
public sealed partial class SummonCreatureScreen : MapBuildingScreen
{
    readonly int _town;
    bool _summoned;
    (int Row, int Slot)? _picked;

    public SummonCreatureScreen(AdventureScreen adv, int heroId, int town) : base(adv, "UI/SummonCreature.(WindowScreen).xdb", heroId, town)
    {
        _town = town;
        Ui.Bus.On("confirm", Close);
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < Army.Slots; i++)
            {
                int r = row, slot = i;
                if (Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}") is { } b) b.Clicked += _ => Pick(r, slot);
                // 00784b40 (CSummonCreatureScreen slot): the stack's creature info as the icon's clicking tooltip.
                if (Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}/icon") is { } icon)
                    H5Reborn.Combat.CreatureTooltip.SetArmySlot(icon, () => Adv.Session.Game, () => Row(r), slot, () => r == 1 ? Hero : GarrisonHero, () => TownState);
            }
        Ui.Find("CreatureSwapMain/HeaderView")?.SetText(TownUi.Text("UI/SummonCreature/HeaderFormat.txt"));
    }

    TownState? TownState => Adv.Session.S.Town(_town);
    HeroState? GarrisonHero => Adv.Session.S.Heroes.Find(x => x.Alive && x.Garrisoned && x.InTown == _town);
    Stack?[] Row(int row) => row == 1 ? Hero.Army : TownState is { } t ? Adv.Session.Game.SummonSourceArmy(t)! : Army.Empty();

    ArmySplit.Side SideOf(int row, int slot) => row == 1
        ? new(HeroId, -1, -1, slot, Row(1))
        : GarrisonHero is { } gh ? new(gh.Id, -1, -1, slot, Row(0)) : new(-1, _town, -1, slot, Row(0));

    void Pick(int row, int slot)
    {
        if (_picked is not { } from)
        {
            if (Row(row)[slot] is { Count: > 0 }) _picked = (row, slot);
            Refresh();
            return;
        }
        _picked = null;
        if (from == (row, slot) || (from.Row == 1 && row == 0)) { Refresh(); return; }   // hero → town: refused (00784bb0)
        var a = SideOf(from.Row, from.Slot);
        var b = SideOf(row, slot);
        if (from.Row == 0 && row == 1)
        {
            if (ArmyMove.ShiftHeld) { OpenSummonSplit(a, b, from.Slot, slot); return; }
            int n = Row(0)[from.Slot]?.Count ?? 0;
            while (n > 0 && Adv.Session.Game.SummonManaCost(Hero, n) > Hero.Mana) n--;
            Summon(from.Slot, slot, n);
            return;
        }
        if (ArmyMove.ShiftHeld) { ArmyMove.OpenSplit(this, a, b, Apply, Refresh); return; }
        if (ArmySplit.Drop(a, b) is { } cmd) Apply(cmd);
        else Refresh();
    }

    void Summon(int src, int dst, int n)
    {
        if (n > 0 && Apply(new SummonCreaturesCmd(HeroId, _town, src, dst, n, !_summoned))) _summoned = true;
        else Refresh();
    }

    /// <summary>
    /// Shift from the town row to the hero (controller 00785040, vtable 00e3fe78, set up by 007869a0): the side minimums
    /// (vf 0x2c = 00784760) are the base ones raised to the hero stack's count (nothing goes back) and, for the town stack,
    /// to its count less the most the mana pays (00864bf0: counts 1, 2, … until 00864b30 is above the mana, at most the
    /// count + 1); the split's apply (00784cf0) summons the hero side's gain, max(value − its count, 0).
    /// </summary>
    void OpenSummonSplit(ArmySplit.Side a, ArmySplit.Side b, int src, int dst)
    {
        int have = b.Stack?.Count ?? 0, count = a.Stack?.Count ?? 0;
        int k = 0;
        while (k <= count && Adv.Session.Game.SummonManaCost(Hero, k + 1) <= Hero.Mana) k++;
        ArmyMove.OpenSplit(this, a, b, Apply, Refresh,
            range: (lo, hi) => (Math.Max(lo, have), (count + have) - Math.Max(count + have - hi, count - k)),
            apply: v => Summon(src, dst, Math.Max(v - have, 0)));
    }

    public override void Refresh()
    {
        base.Refresh();
        if (TownState is not { } t) return;
        var info = TownUi.Text("UI/SummonCreature/Info.txt")
            .Replace("<value=town_name>", Adv.ObjectTitle(_town)).Replace("<value=mana>", Hero.Mana.ToString());
        Ui.Find("CreatureSwapMain/CreatureSwapView")?.SetValue("desc", info);
        // 0064a7e0 (heroicon%d): a row's icon is set (hero vf 0x294(2)) only for a row with a hero — row 0 the garrison
        // hero (town vf 0x18(1), 00785530), row 1 the caster; a town without one keeps the data's Swap_icon (vf 0x64 = 00c98940: none).
        TownUi.SetPicture(Ui.Find("CreatureSwapMain/heroicon1"), TownUi.HeroFace(Hero, large: false));
        if (GarrisonHero is { } gh) TownUi.SetPicture(Ui.Find("CreatureSwapMain/heroicon0"), TownUi.HeroFace(gh, large: false));
        for (int row = 0; row < 2; row++)
        {
            var army = Row(row);
            for (int i = 0; i < Army.Slots; i++)
            {
                var s = army[i];
                var icon = Ui.Find($"CreatureSwapMain/armyholder{row}/creature{i}/icon");
                if (icon == null) continue;
                icon.Visible = s is { Count: > 0 };
                TownUi.SetPicture(icon, s is { Count: > 0 } ? TownUi.CreatureIcon(s.Creature) : null);
                (icon.FindChild("NumberOfCreatures", false, false) as UiNode)?.SetValue("NumberOfCreatures", s?.Count.ToString() ?? "");
                icon.Modulate = _picked == (row, i) ? new Color(1.4f, 1.4f, 1f) : Colors.White;
            }
        }
    }
}
