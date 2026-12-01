using Godot;
using H5.Adventure.State;
using H5.Assets.Scenes;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Campaign;

/// <summary>The campaign mission currently being played (null for custom games).</summary>
public sealed record ActiveMission(CampaignDef Campaign, CampaignMission Mission, int BonusIndex, AdventureSession Session);

/// <summary>
/// The campaign game flow: Single Player → Campaign → campaign → mission → PWL screen
/// (briefing, bonus choice, loading, "press any key") → adventure map → MissionResults →
/// next mission's PWL screen, or back to the menu. Applies the chosen bonus and the heroes
/// carried over from earlier missions (HeroesPool) when the mission's map is loaded.
/// </summary>
public static class CampaignFlow
{
    static List<CampaignDef>? _campaigns;

    public static IReadOnlyList<CampaignDef> Campaigns => _campaigns ??= CampaignLoader.LoadStandardSet(Game.Instance.Xdb);

    static List<CampaignDef>? _userCampaigns;

    /// <summary>The user campaigns (009d2ad0: the Campaign resources under UserCampaigns, from the mounted *.h5c).</summary>
    public static IReadOnlyList<CampaignDef> UserCampaigns => _userCampaigns ??= CampaignLoader.LoadUserCampaigns(Game.Instance.Xdb);

    public static CampaignDef? Find(string internalName) =>
        Campaigns.Concat(UserCampaigns).FirstOrDefault(c => c.InternalName.Equals(internalName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A campaign is open once every campaign it depends on is completed (CCampaignsSet vf 0x10 =
    /// 0050a350: a dependency without a progress entry in the set — not in it — keeps it locked).
    /// </summary>
    public static bool IsUnlocked(CampaignDef c, CampaignProfile p) =>
        c.DependentCampaigns.All(d => Campaigns.Concat(UserCampaigns).FirstOrDefault(x => x.Path.Equals(d, StringComparison.OrdinalIgnoreCase)) is { } dep
                                      && p.IsCampaignCompleted(dep));

    /// <summary>Completed missions can be replayed; the first uncompleted one is the next to play (CCampaign vf 0x1c = 0045ec40).</summary>
    public static bool IsMissionAvailable(CampaignDef c, int mission, CampaignProfile p) =>
        p.IsCompleted(c.InternalName, mission) || Enumerable.Range(0, mission).All(i => p.IsCompleted(c.InternalName, i));

    public static ActiveMission? Active { get; private set; }

    /// <summary>Re-establishes the active mission for a campaign game loaded from a save (game/src/Save).</summary>
    public static void Resume(string campaign, int mission, int bonusIndex, AdventureSession session)
    {
        Active = Find(campaign) is { } c && mission >= 0 && mission < c.Missions.Count
            ? new ActiveMission(c, c.Missions[mission], bonusIndex, session)
            : null;
    }

    /// <summary>Leaves campaign mode (a scenario was loaded or started).</summary>
    public static void ClearActive() => Active = null;

    public static void OpenPwl(Node host, string campaign, int mission)
    {
        var c = Find(campaign);
        if (c == null || mission < 0 || mission >= c.Missions.Count) { GD.PushWarning($"[H5] no campaign mission {campaign}/{mission}"); return; }
        var tree = (SceneTree)Engine.GetMainLoop();
        var pwl = new PwlScreen(c, c.Missions[mission]);
        var layer = new CanvasLayer { Name = "PWL", Layer = 50 };
        tree.Root.AddChild(layer);
        layer.AddChild(pwl);
        // The menu (or the finished adventure screen) goes away behind the PWL screen; the
        // adventure screen opened by StartMission becomes the next current scene.
        if (tree.CurrentScene is { } scene) { scene.QueueFree(); tree.CurrentScene = null; }
        _ = host;
    }

    /// <summary>
    /// Loads the mission's map (world, carried heroes) before the bonus is chosen: the exe builds the world first and
    /// only then lets the PWL screen offer the bonuses, which are checked against it (005a1a50 → 006b38d0).
    /// </summary>
    public static AdventureSession LoadMission(CampaignDef c, CampaignMission m)
    {
        var seed = (ulong)Time.GetTicksUsec();
        var profile = CampaignProfile.Current;
        // 0045f080: the previous mission's extra heroes reach this mission's start info (+0x18).
        var extras = profile.CarriedExtras.GetValueOrDefault(CampaignProfile.CarryKey(c.InternalName, m.Index));
        var session = AdventureSession.Start(m.MapId, seed, difficulty: CampaignMenu.Difficulty, campaign: true, campaignExtras: extras);
        ApplyCarryOver(session, c, m, profile);
        return session;
    }

    /// <summary>Data indices of the bonuses the PWL screen offers for this world, in order (006b38d0 / 006b25e0).</summary>
    public static List<int> OfferedBonuses(AdventureSession s, CampaignMission m) =>
        Enumerable.Range(0, m.Bonuses.Count).Where(i => s.Game.CampaignBonusOffered(s.Human.Index, m.Bonuses[i])).ToList();

    /// <summary>
    /// Gives the chosen bonus and opens the adventure screen. <paramref name="bonusNumber"/> is the 1-based position of
    /// the bonus among the offered ones (006b29d0), stored on the player (vf 0x230) by the bonus command (0042bcb0).
    /// </summary>
    public static AdventureScreen OpenMission(CampaignDef c, CampaignMission m, AdventureSession session, int bonusIndex, int bonusNumber)
    {
        if (bonusIndex >= 0 && bonusIndex < m.Bonuses.Count)
            session.Game.ApplyCampaignBonus(session.Human.Index, m.Bonuses[bonusIndex], bonusNumber);
        Active = new ActiveMission(c, m, bonusIndex, session);
        var screen = AdventureScreen.Open(session);
        // Campaign maps are scripted: host their scripts even before AdventureScreen does it itself.
        // AdventureScreen.Open already added the screen; attach once its map is built.
        screen.WhenLoaded(() => ScriptUiBridge.Attach(screen));
        return screen;
    }

    /// <summary>Loads and opens the mission with a bonus chosen earlier (Restart Mission).</summary>
    public static AdventureScreen StartMission(CampaignDef c, CampaignMission m, int bonusIndex, int bonusNumber) =>
        OpenMission(c, m, LoadMission(c, m), bonusIndex, bonusNumber);

    /// <summary>
    /// Restores the heroes saved for this mission (CCampaign vf 0x20 = 0045f920 → 0045f080: records whose
    /// target campaign and 0-based target mission are this mission's, from any campaign).
    /// </summary>
    static void ApplyCarryOver(AdventureSession s, CampaignDef c, CampaignMission m, CampaignProfile p)
    {
        if (!p.CarriedHeroes.TryGetValue(CampaignProfile.CarryKey(c.InternalName, m.Index), out var heroes)) return;
        foreach (var saved in heroes)
            if (s.Game.HeroByNameAnywhere(saved.ScriptName) is { } h) s.Game.ApplyCampaignRecord(h, saved);
    }

    /// <summary>Called when the active mission's game ends; records progress and carries heroes forward (CCampaign vf 0x24 = 0045fab0).</summary>
    public static void OnMissionEnded(bool won)
    {
        if (Active is not { } a) return;
        var p = CampaignProfile.Current;
        if (won)
        {
            p.MarkCompleted(a.Campaign.InternalName, a.Mission.Index);
            foreach (var pool in a.Mission.HeroesPool)
            {
                var h = a.Session.Game.HeroByNameAnywhere(pool.HeroScriptName);
                if (h == null) continue;
                if (a.Campaign.CarryTarget(pool, Campaigns) is not { } target) continue;
                var key = CampaignProfile.CarryKey(target.Campaign.InternalName, target.Mission);
                if (!p.CarriedHeroes.TryGetValue(key, out var list)) p.CarriedHeroes[key] = list = new();
                list.RemoveAll(x => x.ScriptName == h.DefId);
                list.Add(H5.Adventure.Engine.CampaignHeroRecord.From(h));
            }
            // 0045f460: Count beyond the entries (plus empty entries) takes the most experienced heroes into the won
            // mission's record, which 0045f080 hands to the next mission of the campaign.
            var mine = a.Session.S.Heroes.Where(h => h.Alive && h.Owner == a.Session.Human.Index).ToList();
            var extras = H5.Adventure.Engine.CampaignHeroRecord.ExtraHeroes(mine, a.Mission.HeroesPoolCount, a.Mission.HeroesPool.Count,
                a.Mission.HeroesPool.Count(e => e.HeroScriptName.Length == 0));
            var nextKey = CampaignProfile.CarryKey(a.Campaign.InternalName, a.Mission.Index + 1);
            if (extras.Count > 0) p.CarriedExtras[nextKey] = extras.Select(H5.Adventure.Engine.CampaignHeroRecord.From).ToList();
            else p.CarriedExtras.Remove(nextKey);
            p.Save();
        }
    }

    /// <summary>After the results window: the next mission's PWL screen, or the campaign menu.</summary>
    public static void Continue(Node host, bool won)
    {
        var a = Active;
        Active = null;
        if (a != null && won && a.Mission.Index + 1 < a.Campaign.Missions.Count)
        {
            OpenPwl(host, a.Campaign.InternalName, a.Mission.Index + 1);
            return;
        }
        CampaignMenu.OpenOnStart = a != null;
        CampaignMenu.OpenUserList = a != null && UserCampaigns.Contains(a.Campaign);
        // 00693370 (mission won, last mission of the campaign): the select-campaign submenu's message flag (+0x48,
        // 00699b90) is set when the campaign is now completed (CCampaign vf 0x0c); the list then opens (state 0xc).
        if (a != null && won && CampaignProfile.Current.IsCampaignCompleted(a.Campaign)) CampaignMenu.PendingCompletionMessage = true;
        host.GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    }
}
