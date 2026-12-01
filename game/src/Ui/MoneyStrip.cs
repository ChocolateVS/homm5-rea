using Godot;

namespace H5Reborn.Ui;

/// <summary>
/// The money strip window (UIGameRoot ID_MONEY_VIEW_WINDOW_GATHERING = UI/FortHill/ToolTip/Money): 007808c0 creates it
/// (window factory 00a4aa50 vf 0x28 over the gathering found by 00575700) and fills it with 007804e0(cost): each resource
/// row (wood, ore, mercury, crystal, sulfur, gem, gold) is shown only when its amount is above 0 (00780050), its text
/// value set as "value" when the purse covers it and "valuered" when not; "Free" is shown when every amount is 0; then
/// the gathering's vf 0x1c (re-arrange).
/// </summary>
public static class MoneyStrip
{
    public const string Id = "ID_MONEY_VIEW_WINDOW_GATHERING";
    static readonly string[] Rows = { "wood", "ore", "mercury", "crystal", "sulfur", "gem", "gold" };

    /// <summary>Creates the strip under <paramref name="parent"/> of <paramref name="screen"/> and fills it.</summary>
    public static UiNode? Create(UiScreen screen, H5.Core.Ui.UiWindow parent, H5.Core.Data.Resources cost, H5.Adventure.State.Purse? purse)
    {
        if (screen.CreateRootWindow(Id, parent) is not { } strip) return null;
        Fill(screen, strip, cost, purse);
        return strip;
    }

    /// <summary>007804e0: rows by amount, value / valuered against the purse, Free when nothing is asked.</summary>
    public static void Fill(UiScreen screen, UiNode strip, H5.Core.Data.Resources cost, H5.Adventure.State.Purse? purse)
    {
        int[] c = { cost.Wood, cost.Ore, cost.Mercury, cost.Crystal, cost.Sulfur, cost.Gem, cost.Gold };
        for (int i = 0; i < Rows.Length; i++)
        {
            if (strip.Window.Find(Rows[i]) is not { } rw || screen.NodeOf(rw) is not { } r) continue;
            r.Visible = rw.Visible = c[i] > 0;
            if (rw.Find("value") is { } vw && screen.NodeOf(vw) is { } v)
            {
                bool red = purse != null && purse[i] < c[i];
                v.SetValue(red ? "valuered" : "value", c[i].ToString());
                v.SetValue(red ? "value" : "valuered", "");
            }
        }
        if (strip.Window.Find("Free") is { } fw && screen.NodeOf(fw) is { } free) free.Visible = fw.Visible = c.All(x => x <= 0);
        screen.QueueRelayout();
    }
}
