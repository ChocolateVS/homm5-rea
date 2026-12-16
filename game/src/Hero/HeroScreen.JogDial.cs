using Godot;
using H5.Adventure.Engine;
using H5Reborn.Adventure;
using H5Reborn.Town;
using H5Reborn.Ui;
using HeroState = H5.Adventure.State.HeroState;

namespace H5Reborn.Hero;

/// <summary>
/// The hero screen's jog dial outside the Memory Mentor mode (006c5380, normal branch; clicks reach 006c85b0 by
/// button index): 0 exit (00783710: UIGameRoot ExitWithDay_(day % 7 + 1), tooltip ExitBtnTooltip with Day / Week /
/// Month / WeekName, 00783370) → close (006d0960); 1 ToLeft (tooltip PrevHero) → 006c4a80; 3 ToRight (NextHero) →
/// 006c49c0; both enabled without a second hero. 2 HeroScreen_DismissHero (DismissHero_Tooltip) → 006c11a0, enabled
/// without a second hero, when the player allows it (player vf 0x3c) and +0x760 (006cae0e: the hero has a map object,
/// world vf 0x100, and the screen is not over the town screen). 4 HeroScreen_CreatureInfo (CreatureInfo_Tooltip) →
/// 006c6c70(0).
/// </summary>
public partial class HeroScreen
{
    UiScreen? _jog;
    string _page = "Army";

    void SetUpJogDial()
    {
        _jog = new UiScreen("UI/Common/JogDial/JogDial.xdb", _ui.Bus);
        AddChild(_jog);
        var w = _adv.Session.S;
        int day = w.Day - 1;
        SetJog("button_0", $"ExitWithDay_{day % 7 + 1}", (UiGameRoot.Text("ExitBtnTooltip") ?? "")
            .Replace("<value=Day>", (day % 7 + 1).ToString()).Replace("<value=Week>", (day / 7 % 4 + 1).ToString())
            .Replace("<value=Month>", (day / 28 + 1).ToString()).Replace("<value=WeekName>", AdvTexts.WeekName(w.MoonWeek)), true);
        // A tavern offer (preview) is not in the player's hero list (mode 1): dismiss is off (006c5cfc); previous / next
        // are enabled when 006c2550 / 006c25b0 give the other offer.
        bool single = _meet == null && !_preview;
        SetJog("button_1", "ToLeft", HT("PrevHero"), _preview ? PreviewTarget(-1) != null : single);
        SetJog("button_3", "ToRight", HT("NextHero"), _preview ? PreviewTarget(+1) != null : single);
        SetJog("button_2", "HeroScreen_DismissHero", HT("DismissHero_Tooltip"), single && CanDismiss());
        SetJog("button_4", "HeroScreen_CreatureInfo", HT("CreatureInfo_Tooltip"), true);
        _ui.Bus.On("jd_button_0_reaction", CloseHeroScreen);
        _ui.Bus.On("jd_button_1_reaction", () => StepHero(-1));
        _ui.Bus.On("jd_button_3_reaction", () => StepHero(+1));
        _ui.Bus.On("jd_button_2_reaction", AskDismiss);
        _ui.Bus.On("jd_button_4_reaction", ShowCreatureInfo);
    }

    /// <summary>Dev (screenshots): sends a message on the screen's bus as a click would.</summary>
    public void DevSend(string message) => _ui.Bus.Send(message);

    void SetJog(string name, string rootId, string tooltip, bool enabled)
    {
        if (_jog?.Find(name) is not { } btn) return;
        if (UiGameRoot.Button(rootId) is { } path && Game.Instance.Fs.Exists(path))
            UiDrawableHelper.Apply(btn, Game.Instance.Xdb.Load(path).Root!, path);
        btn.SetTooltip(tooltip);
        btn.Enabled = enabled;
    }

    /// <summary>
    /// 006c5c80..006c5cf0: dismissing needs no second hero, +0x760 (a map object for the hero and no town screen
    /// underneath) and the heroes pool's consent (world vf 0x74 → vf 0x3c = 00ce7890: the engine's dismiss rule).
    /// </summary>
    bool CanDismiss() => _town == null && !_hero.Garrisoned && _adv.Session.Game.CanDismiss(_hero);

    /// <summary>
    /// 006c4a80 / 006c49c0: the previous / next hero in the owner's hero list (player vf 0xc0), wrapping around; the
    /// screen is closed and opened again for that hero on the same page (006c4880 → 006d0960, 006c43d0).
    /// </summary>
    void StepHero(int delta)
    {
        if (_meet != null) return;
        if (_preview)
        {
            if (PreviewTarget(delta) is not { } id || _previewBuild == null) return;
            var host = GetParent<Control>();
            QueueFree();
            OpenPreview(_adv, _previewBuild(id), _town!, host, _previewOffers.Prev, _previewOffers.Next, _previewBuild, id, _page);
            return;
        }
        // 006c4a80 / 006c49c0 step through the player's hero list (vf 0xc0), in the order the heroes joined.
        var list = _adv.Session.Game.PlayerHeroList(_hero.Owner);
        int i = list.IndexOf(_hero);
        if (i < 0 || list.Count == 0) return;
        var next = list[((i + delta) % list.Count + list.Count) % list.Count];
        if (next == _hero) return;
        var parent = GetParent();
        var screen = new HeroScreen(_adv, next, _town) { _startPage = _page };
        QueueFree();
        parent.AddChild(screen);
    }

    string? _startPage;

    /// <summary>
    /// 006c2550 (previous) / 006c25b0 (next) in mode 1: the screen's +0x774 / +0x778 hero (tavern offer 1 / 2) when it
    /// exists and is not the hero shown, else none.
    /// </summary>
    string? PreviewTarget(int delta)
    {
        var id = delta < 0 ? _previewOffers.Prev : _previewOffers.Next;
        return id != null && id != _previewShown ? id : null;
    }

    /// <summary>
    /// 006c11a0: a question box (00679150, type 1) with the screen's related texts DismissHeader / DismissWarning; its
    /// Yes (message 0xb92c1301, 006d0e0d) sends a CRemoveObjectCmd for the hero's map object (ours DismissHeroCmd, see
    /// the engine's DismissHero) and closes the screen (006c41b0).
    /// </summary>
    void AskDismiss()
    {
        if (_meet != null || !CanDismiss()) return;
        AdvDialogs.YesNo(this, HT("DismissHeader"), HT("DismissWarning"), null, yes =>
        {
            if (!yes) return;
            if (Apply(new DismissHeroCmd(_hero.Id) { Player = _hero.Owner })) CloseHeroScreen();
        });
    }

    /// <summary>006c6c70(0): creature info for the hero's first stack.</summary>
    void ShowCreatureInfo()
    {
        int slot = Array.FindIndex(_hero.Army, s => s is { Count: > 0 });
        if (slot < 0) return;
        var stack = _hero.Army[slot]!;
        var (allowed, controllable) = InfoRules(_hero.Id);
        // A tavern offer (mode 1): the provider holds the preview hero's stack; nothing can be applied to it.
        var ctx = _preview
            ? new Interaction.CreatureInfoWindow.ArmyContext(_adv.Session.S, _hero.Id, -1, slot, allowed, controllable, _ => false)
                { Engine = _adv.Session.Game, Snapshot = _hero }
            : new Interaction.CreatureInfoWindow.ArmyContext(_adv.Session.S, _hero.Id, -1, slot, allowed, controllable,
            cmd => Apply(cmd)) { UpgradeTown = UpgradeTown(_hero.Id), Engine = _adv.Session.Game };
        Interaction.CreatureInfoWindow.Show(this, stack.Creature, stack.Count, _hero, ctx);
    }

    /// <summary>
    /// 006c6c70 → 00789600: dismiss is allowed unless the screen is in mode 1 (a tavern offer) or a duel mode (3 / 5 / 6
    /// without the DAT_00fdf0b4 cheat; not reachable here); the stack is controllable (+0x1ca, 0x80000001) when it is in
    /// the shown hero's army (+0x1b0) or the second hero (+0x1b4) has the same owner (006c1b90).
    /// </summary>
    /// <summary>
    /// The creature info provider's upgrader (0078b340): the hero screen passes none (006c6ee8: ECX = 0), so the provider
    /// takes the player's selected town (player vf 0x90 = +0xc, set by vf 0x94) when the shown army is that town's
    /// visiting or garrison hero (town vf 0(0) / vf 0(1)), as its IAdvMapUpgrader (town vf 4). Ours keeps no map
    /// selection of towns: the town is the one whose screen this hero screen was opened from.
    /// </summary>
    int UpgradeTown(int heroId) =>
        _town != null && _adv.Session.S.Hero(heroId) is { } h && h.InTown == _town.Town.Object ? _town.Town.Object : -1;

    (bool DismissAllowed, bool Controllable) InfoRules(int heroId)
    {
        bool controllable = heroId == _hero.Id || (_meet is { } m && _adv.Session.S.Hero(heroId) is { } o && o.Owner == _hero.Owner);
        return (!_preview, controllable);
    }
}
