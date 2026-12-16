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
/// UNVERIFIED: the row icons (town icon on row 0, the hero's face on row 1); GAP: Shift's split from the town row to the
/// hero (the drag controller 00785040, 007869a0) is taken as a whole-stack summon.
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
        if (from.Row == 0 && row == 1)
        {
            var g = Adv.Session.Game;
            int n = Row(0)[from.Slot]?.Count ?? 0;
            while (n > 0 && g.SummonManaCost(Hero, n) > Hero.Mana) n--;
            if (n > 0 && Apply(new SummonCreaturesCmd(HeroId, _town, from.Slot, slot, n, !_summoned))) _summoned = true;
            else Refresh();
            return;
        }
        var a = SideOf(from.Row, from.Slot);
        var b = SideOf(row, slot);
        if (ArmyMove.ShiftHeld) { ArmyMove.OpenSplit(this, a, b, Apply, Refresh); return; }
        if (ArmySplit.Drop(a, b) is { } cmd) Apply(cmd);
        else Refresh();
    }

    public override void Refresh()
    {
        base.Refresh();
        if (TownState is not { } t) return;
        var info = TownUi.Text("UI/SummonCreature/Info.txt")
            .Replace("<value=town_name>", Adv.ObjectTitle(_town)).Replace("<value=mana>", Hero.Mana.ToString());
        Ui.Find("CreatureSwapMain/CreatureSwapView")?.SetValue("desc", info);
        TownUi.SetPicture(Ui.Find("CreatureSwapMain/heroicon1"), TownUi.HeroFace(Hero, large: false));
        if (Ui.Find("CreatureSwapMain/heroicon0") is { } ti) TownUi.SetPicture(ti, AdvHud.TownIcon(t));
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
