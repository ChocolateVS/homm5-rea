using Godot;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// Town creature upgrades (UI/UpgradeCreature): the garrison (row 0) and the visiting hero's army (row 1);
/// a stack's button pops up the stock choose-upgrade item with the upgrades the town's upgraded dwelling
/// offers, priced as upgraded cost − base cost per creature (exe FUN_004bb570).
/// </summary>
public sealed partial class UpgradeCreaturesScreen : TownSubScreen
{
    UiScreen? _choose;

    public UpgradeCreaturesScreen(TownScreen owner) : base(owner, "UI/UpgradeCreature.(WindowScreen).xdb")
    {
        Ui.Bus.On("confirm", Close);
        Ui.SetVisible("dndicon", false);
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < Army.Slots; i++)
            {
                int r = row, slot = i;
                if (Ui.Find($"armyholder{row}/creature{i}/button") is { } b) b.Clicked += _ => OpenChoice(r, slot);
                // 00661340 (at 00661a51): a stack's icon gets its creature record (004bd5d0 over the row's army) as the
                // clicking tooltip; an empty slot's is cleared (vf 0x74(0)).
                if (Ui.Find($"armyholder{row}/creature{i}/icon") is { } icon)
                    H5Reborn.Combat.CreatureTooltip.SetArmySlot(icon, () => Owner.Session.Game, () => RowArmy(r), slot, () => RowHero(r), () => Owner.Town);
            }
        // Dev: H5_TOWN_UPGRADE_CHOICE=<garrison slot> opens that stack's choose-upgrade item (screenshots).
        if (int.TryParse(System.Environment.GetEnvironmentVariable("H5_TOWN_UPGRADE_CHOICE"), out int dev))
            Ready += () => Callable.From(() => OpenChoice(0, dev)).CallDeferred();
    }

    HeroState? RowHero(int row) => row == 1 ? Owner.VisitingHero() : null;

    Stack?[]? RowArmy(int row) => row == 0 ? Owner.Town.Garrison : RowHero(1)?.Army;

    /// <summary>The town provider's vf 0 / vf 8 (<see cref="H5.Adventure.Engine.Adventure.TownCanUpgrade"/>) for the option leading to <paramref name="target"/>.</summary>
    bool Allowed(string creature, string target)
    {
        var game = Owner.Session.Game;
        for (int u = 1; u <= 2; u++)
            if (game.UpgradeQuote(creature, u, 1, false).Target == target) return game.TownCanUpgrade(Owner.Town, creature, u);
        return false;
    }

    public override void Refresh()
    {
        base.Refresh();
        var game = Owner.Session.Game;
        // 0064a7e0 (via the shared two-row refresh 0064b230): heroicon%d is shown (vf 0x44(1)) and given the row hero's
        // face (hero vf 0x294(2)) only for a row with a hero; a row without one leaves the icon as it is (never hidden).
        if (Owner.GarrisonHero() is { } gh) { Ui.Find("heroicon0")!.Visible = true; TownUi.SetPicture(Ui.Find("heroicon0"), TownUi.HeroFace(gh, large: false)); }
        if (Owner.VisitingHero() is { } vh) { Ui.Find("heroicon1")!.Visible = true; TownUi.SetPicture(Ui.Find("heroicon1"), TownUi.HeroFace(vh, large: false)); }
        for (int row = 0; row < 2; row++)
        {
            var army = RowArmy(row);
            Ui.Find($"armyholder{row}")!.Visible = army != null;
            for (int i = 0; i < Army.Slots; i++)
            {
                var s = army?[i];
                var icon = Ui.Find($"armyholder{row}/creature{i}/icon");
                TownUi.SetPicture(icon, s is { Count: > 0 } ? TownUi.CreatureIcon(s.Creature) : null);
                (icon?.FindChild("NumberOfCreatures", false, false) as UiNode)?.SetValue("NumberOfCreatures", s is { Count: > 0 } ? s.Count.ToString() : "");
                Ui.SetVisible($"armyholder{row}/creature{i}/selection", false);
                if (Ui.Find($"armyholder{row}/creature{i}/button") is { } b)
                    b.Enabled = s is { Count: > 0 } && Enumerable.Range(1, 2).Any(u =>
                        game.UpgradeQuote(s.Creature, u, s.Count, false).Target is { } t && Allowed(s.Creature, t));
            }
        }
    }

    void OpenChoice(int row, int slot)
    {
        _choose?.QueueFree();
        _choose = null;
        var s = RowArmy(row)?[slot];
        if (s is not { Count: > 0 } || Ui.Find($"armyholder{row}/creature{slot}") is not { } cell) return;
        var hero = RowHero(row);
        _choose = UpgradeChooser.Open(this, cell, Owner.Session.Game, Me, s.Creature, s.Count, hillFort: false, t => Allowed(s.Creature, t), upgrade =>
        {
            _choose = null;
            Apply(new UpgradeCreatureCmd(hero?.Id ?? -1, Owner.Town.Object, slot, upgrade) { Player = Me.Index });
        }, Ui.Find("UpgradeCreatures"));   // 0065fb60: the town's window dimmed through its BIG_BACKGROUND mask
    }

    public override void _GuiInput(InputEvent e)
    {
        if (_choose != null && e is InputEventMouseButton { Pressed: true }) { _choose.QueueFree(); _choose = null; }
    }
}
