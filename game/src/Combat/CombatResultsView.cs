using Godot;
using H5.Combat;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The combat results screen (UI/CombatResults, N_COMBAT_RESULTS_SCREEN_ID; exe init 00581a70, fill 005836a0), shared by
/// the combat screen (00584b20) and the adventure map's quick combat (00582470, <see cref="ShowInProgress"/>).
/// </summary>
public sealed class CombatResultsView
{
    const string ResultTexts = "UI/CombatResults/";

    public UiScreen Screen { get; }
    readonly Dictionary<string, int> _lossOffsets = new();
    BattleState? _state;
    int _me;

    public CombatResultsView()
    {
        Screen = new UiScreen("UI/CombatResults.(WindowScreen).xdb") { MouseFilter = Control.MouseFilterEnum.Stop };
        // The init (00581a70) hides Replay, ReplaySave, the Icon and the sacrifice/spent block (SpentResources, ResourceBlock).
        Screen.SetVisible("Replay", false);
        Screen.SetVisible("ReplaySave", false);
        Screen.SetVisible("SpentResources", false);
        Screen.SetVisible("ResourceBlock", false);
        // Left/Right scroll a list by one icon (exe FUN_00585920 / FUN_00585940, refreshed by FUN_00580ee0).
        Screen.Bus.On("Left", (_, n) => Scroll(n, -1));
        Screen.Bus.On("Right", (_, n) => Scroll(n, +1));
    }

    static string Txt(string n) => UiResources.Instance.Text(ResultTexts + n + ".txt") ?? "";

    /// <summary>
    /// The quick combat's look until the battle is over (00582470): Ok disabled, Replay shown, ReplaySave hidden,
    /// DescriptionHeader and DescriptionText show their related text CombatInProgress ("Combat in progress" / "Please
    /// wait for combat results or enter combat by yourself."), the Icon its related texture CombatInProgress.
    /// </summary>
    public void ShowInProgress()
    {
        if (Screen.Find("Ok") is { } ok) ok.Enabled = false;
        Screen.SetVisible("Replay", true);
        Screen.SetVisible("ReplaySave", false);
        if (Screen.Find("DescriptionHeader") is { } header)
        {
            header.SetValue("val", UiResources.StripMarkup(Txt("CombatInProgressHeader")));
            header.Visible = true;
        }
        if (Screen.Find("DescriptionText") is { } text)
        {
            text.SetValue("player_hint", "");
            text.SetValue("no_army", "");
            text.SetValue("val", Txt("CombatInProgress"));
            text.Visible = true;
        }
        if (Screen.Find("Header/Icon") is { } icon)
        {
            CombatHud.SetTex(icon, Game.Instance.LoadTexture(ResultTexts + "CombatInProgress.(Texture).xdb"));
            icon.Visible = true;
        }
        foreach (var group in new[] { "LostUnits", "DestroyedUnits" })
        {
            for (int i = 0; Screen.Find($"{group}/Units/CreatureIcon_{i}") is { } slot; i++) slot.Visible = false;
            if (Screen.Find($"{group}/UnitsButtons") is { } ubs) ubs.Visible = false;
        }
    }

    /// <summary>The finished battle from side <paramref name="me"/>'s view; <paramref name="exp"/> &lt; 0: the winner has no hero.</summary>
    public void Fill(BattleState s, int me, int? winner, string reason, long exp)
    {
        _state = s;
        _me = me;
        var res = Screen;
        int enemy = 1 - me;
        bool won = winner == me;
        var header = UiResources.StripMarkup(UiResources.Instance.Text(ResultTexts + (won ? "Victory.txt" : "Defeat.txt")) ?? (won ? "Victory!" : "Defeat!"));
        res.Find("DescriptionHeader")?.SetValue("val", header);
        var r = reason.ToLowerInvariant();
        string outcome = won
            ? (r.Contains("surrender") ? "EnemySurrender" : r.Contains("fled") || r.Contains("retreat") ? "EnemyFled" : "EnemyDefated")
            : (r.Contains("surrender") ? "HeroSurrender" : r.Contains("fled") || r.Contains("retreat") ? "HeroFled" : "HeroDefeated");
        // Exe FUN_005836a0: DescriptionText (DescriptionText_Format) gets the outcome text (type 1 defeated / 2 fled /
        // 3 surrendered) as val and, when the enemy was destroyed but the winner kept no troops, no_army =
        // WINNER_HAS_NO_ARMY; DescriptionExp (DescriptionExp_Format, hidden by the init 00581a70) is shown with HeroExp
        // (own victory) or EnemyExp and the winner's experience only when the winning side has a hero. Both are then
        // added as items of the HeaderCont scrollable container (slot 8 at 00583da3 / 00583dc4), which stacks them
        // (008888e0) — they all sit at (0,0) in the xdb.
        if (res.Find("HeaderCont") is UiScrollableContainer cont)
        {
            bool destroyed = outcome is "EnemyDefated" or "HeroDefeated";
            bool winnerNoArmy = destroyed && winner is int ws && !s.Units.Any(u => u.Side == ws && u.Alive && u.Kind == UnitKind.Creature);
            if (res.Find("DescriptionText") is { } text)
            {
                text.SetValue("player_hint", "");
                text.SetValue("val", Txt(outcome));
                text.SetValue("no_army", winnerNoArmy ? Txt("WINNER_HAS_NO_ARMY") : "");
                cont.AddItem(text);
            }
            if (res.Find("DescriptionExp") is { } expView)
            {
                if (exp >= 0) expView.SetValue("val", (won ? Txt("HeroExp") : Txt("EnemyExp")).Replace("<value=exp>", exp.ToString()));
                cont.AddItem(expView);
                expView.Visible = expView.Window.Visible = exp >= 0;
            }
        }
        var h = s.Heroes[me];
        if (h.Present) CombatHud.SetTex(res.Find("Header/Icon"), UiResources.Instance.Texture(CombatIcons.Hero(h.HeroId, true)));
        _lossOffsets.Clear();
        FillLosses("LostUnits", me);
        FillLosses("DestroyedUnits", enemy);
    }

    void Scroll(UiNode? from, int step)
    {
        if (_state == null) return;
        foreach (var (group, side) in new[] { ("LostUnits", _me), ("DestroyedUnits", 1 - _me) })
            if (from != null && Screen.Find(group + "/UnitsButtons") is { } ub && ub.IsAncestorOf(from))
            {
                _lossOffsets[group] = _lossOffsets.GetValueOrDefault(group) + step;
                FillLosses(group, side);
            }
    }

    /// <summary>
    /// One results list (exe icon list FUN_005814d0 / FUN_00580ee0): CreatureIcon_0..n-1 show entries offset..offset+n-1,
    /// Left is enabled while offset &gt; 0, Right while offset &lt; entries − icons, and UnitsButtons is shown only when
    /// either can scroll.
    /// </summary>
    void FillLosses(string group, int side)
    {
        var res = Screen;
        var losses = _state!.Units.Where(u => u.Side == side && u.Kind == UnitKind.Creature && !u.Summoned)
            .Select(u => (u.CreatureId, Lost: u.InitialCount - Math.Max(0, u.Count))).Where(x => x.Lost > 0).ToList();
        int icons = 0;
        while (res.Find($"{group}/Units/CreatureIcon_{icons}") != null) icons++;
        int maxOffset = Math.Max(0, losses.Count - icons);
        int offset = Math.Clamp(_lossOffsets.GetValueOrDefault(group), 0, maxOffset);
        _lossOffsets[group] = offset;
        for (int i = 0; i < icons; i++)
        {
            var slot = res.Find($"{group}/Units/CreatureIcon_{i}")!;
            int k = offset + i;
            if (k < losses.Count)
            {
                CombatHud.SetTex(slot, UiResources.Instance.Texture(CombatIcons.Creature(losses[k].CreatureId, false)));
                // 00580d50: the Number child is shown only for a count of 2 or more (or 1 with the entry's +8 set, which
                // 005827f0 leaves 0 for creature entries).
                if (res.Find($"{group}/Units/CreatureIcon_{i}/Number") is { } num)
                {
                    num.SetValue("Number", losses[k].Lost.ToString());
                    num.Visible = losses[k].Lost >= 2;
                }
                slot.Visible = true;
                // 00580d50 at 00580eae: the icon gets a clicking tooltip creator (006b7c80) over its entry's record (+0x14), which
                // 005827f0 built for a creature entry as an SObjCommonTooltip (00585cb0, vtable 00e1564c) from the creature's
                // SCreatureVisual (creature record +0xf4, 004bdad0): name = CreatureNameFileRef (+0x44), description =
                // DescriptionFileRef (+0x5c), no third text; a creature with no visual gets an empty one.
                string cid = losses[k].CreatureId;
                ClickingTooltip.SetCommon(slot, () => Game.Instance.Db.Creatures.GetValueOrDefault(cid) is { VisualPath: not null } c
                    ? (c.Name ?? "", c.Description ?? "", "") : ("", "", ""), () => Screen.UiScale);
            }
            else
            {
                slot.Visible = false;
                ClickingTooltip.Set(slot, null);
            }
        }
        bool left = offset > 0, right = offset < maxOffset;
        if (res.Find($"{group}/UnitsButtons/Left") is { } l) l.Enabled = left;
        if (res.Find($"{group}/UnitsButtons/Right") is { } rr) rr.Enabled = right;
        if (res.Find($"{group}/UnitsButtons") is { } ubs) ubs.Visible = left || right;
    }
}
