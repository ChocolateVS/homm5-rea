using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// The town shortcuts on buttons 1 and 3 of the 5-button jog dial that the town's sub-screens share: the jog class
/// 00784030 (vtable 00e3fd2c), made by 00783f10 → 00783a60, is handed an interface — the town screen's +0x18c from the
/// tavern (006186b0 → 006371b0, tavern +0x22c) and the marketplace (006183c0 → 0062d690(…, +0x18c) → 0062c870 →
/// 00783f10, one dial for the market, artifact and mail pages: their page set-ups 0062e7f0 / 00623160 set only
/// buttons 2 and 4). Button 1 is EnterDwellings with the ToLeft tooltip, enabled when interface vf 4(0) ≠ 0; button 3
/// BuildPlan when vf 4(1) = 1, else BuildPlanDone, tooltip ToRight, enabled when vf 4(1) ≠ 0 (the values as
/// TownBuildScreen.UpdateJog). Without an interface (00783b33: +0x3c null) both keep their looks and are disabled —
/// never hidden: the map tavern / den (00638970 / 00638670 leave tavern +0x22c unset) and the trading post's market
/// (005a5d90 → 0062d770; UNVERIFIED: the interface argument is taken as none). A click calls the interface's slot 0
/// (007832b0), as on the build screen.
/// </summary>
public static class TownJog
{
    public static void SetShortcuts(UiScreen jog, UiMessageBus bus, TownScreen? town)
    {
        bool owns = town != null && town.OwnsTown();
        int plan = owns ? 1 + (town!.Town.BuiltToday ? 1 : 0) : 0;
        Set(jog, "button_1", "EnterDwellings", TownUi.Text(Text("ToLeft"), ""));
        Set(jog, "button_3", plan == 1 ? "EnterTownBuild" : "EnterTownBuildDone", TownUi.Text(Text("ToRight"), ""));
        if (jog.Find("button_1") is { } dwellings) { dwellings.Visible = true; dwellings.Enabled = owns && town!.CanEnterFort(); }
        if (jog.Find("button_3") is { } buildPlan) { buildPlan.Visible = true; buildPlan.Enabled = plan != 0; }
        if (town == null) return;
        bus.On("jd_button_1_reaction", () => { if (town.OwnsTown() && town.CanEnterFort()) town.OpenSub("fort"); });
        bus.On("jd_button_3_reaction", () => { if (town.OwnsTown()) town.OpenSub("hall"); });
    }

    static string Text(string name) => $"UI/Common/JogDial/TownJogDial/{name}.txt";

    static void Set(UiScreen jog, string name, string preset, string tooltip)
    {
        if (jog.Find(name) is not { } btn) return;
        var path = $"UI/Common/JogDial/Buttons/{preset}.(JogDialButton).xdb";
        if (Game.Instance.Fs.Exists(path)) UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.SetTooltip(tooltip);
    }
}
