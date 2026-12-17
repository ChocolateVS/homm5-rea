using H5.Adventure.Engine;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// Stronghold Slave Market (UI/StrongholdSlaveMarket, CStrongholdSlaveMarket@NUI vtable 0xe43174; enter_special →
/// FUN_00618dc0 (only with TB_SPECIAL_5 built) → FUN_007b9fc0). Button switch FUN_007b99c0: stack not removable →
/// state 2 + T_BUTTON_RED_UNREMOVEABLE; not sellable → state 2 + T_BUTTON_RED_UNSELLABLE; else state 0 +
/// T_BUTTON_GREEN (button enabled in every case); the creature tooltip shows sell_gain. Click (base 0064b9b0: state 0
/// only → FUN_007b9d30) → <see cref="SellCreatureCmd"/> + FORTHILL_UPGRADE_CREATURES_SOUND.
/// </summary>
public sealed partial class SlaveMarketScreen : CreatureTransformScreen
{
    const string Texts = "UI/StrongholdSlaveMarket/Texts.(WindowRelatedTexts).xdb";

    public SlaveMarketScreen(TownScreen owner) : base(owner, "UI/StrongholdSlaveMarket.(WindowScreen).xdb")
    {
        // 007b99c0 (007b9c66..007b9cc7): the slot's icon gets a clicking tooltip (vf 0x74 ← 006b7c80) of the slot's stack
        // (004bd5d0), cleared (vf 0x74(0)) without one.
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < H5.Adventure.State.Army.Slots; i++)
            {
                int r = row;
                if (Ui.Find($"armyholder{row}/creature{i}/icon") is { } icon)
                    H5Reborn.Combat.CreatureTooltip.SetArmySlot(icon, () => Owner.Session.Game, () => RowArmy(r), i, () => RowHero(r), () => r == 0 ? Owner.Town : null);
            }
    }

    public static bool CanOpen(TownScreen owner) =>
        owner.Town.Type == "TOWN_STRONGHOLD" && owner.Town.Level(H5.Adventure.Engine.Adventure.SlaveMarket) > 0;

    protected override (int State, bool Enabled, string? Tip) ButtonFor(int row, int slot)
    {
        var q = Owner.Session.Game.SlaveMarketQuoteFor(Owner.Town, RowHero(row), slot);
        if (!q.Removable) return (2, true, UiGameRoot.RelatedTextAt(Texts, "T_BUTTON_RED_UNREMOVEABLE"));
        if (!q.Sellable) return (2, true, UiGameRoot.RelatedTextAt(Texts, "T_BUTTON_RED_UNSELLABLE"));
        var gain = TownUi.Text("UI/StrongholdSlaveMarket/ArmyHolder/Creature/sell_gain.txt", "Sum will be paid:");
        return (0, true, $"{UiGameRoot.RelatedTextAt(Texts, "T_BUTTON_GREEN")}<br>{gain} {MapBuildingScreen.CostText(q.Price)}");
    }

    protected override void Clicked(int row, int slot)
    {
        var hero = RowHero(row);
        var q = Owner.Session.Game.SlaveMarketQuoteFor(Owner.Town, hero, slot);
        if (!q.Removable || !q.Sellable) return;
        // FUN_007b9d30: validate, send, FORTHILL_UPGRADE_CREATURES_SOUND; no confirmation.
        if (Apply(new SellCreatureCmd(Owner.Town.Object, hero?.Id ?? -1, slot) { Player = Me.Index }))
            Audio.AudioSystem.PlayNamed("FORTHILL_UPGRADE_CREATURES_SOUND");
    }
}
