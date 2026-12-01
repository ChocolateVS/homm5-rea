using Godot;
using H5.Adventure.State;
using H5.Assets.Scenes;
using H5Reborn.Adventure;
using H5Reborn.Profiles;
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

    /// <summary>
    /// The User Campaign menu's list (0069a600 → 0076f3f0(9)): 0076ee60(0) rebuilds the progress list from
    /// CustomCampaign.sav keeping the entries whose campaign is still among the user campaigns (00cf0e30), then the last
    /// nine are taken in list order (index count − 9, clamped to 0, to the end).
    /// </summary>
    public static List<CampaignDef> UserMenuCampaigns(CampaignProfile p)
    {
        var list = LoadedUserCampaigns(p);
        return list.Skip(Math.Max(0, list.Count - 9)).ToList();
    }

    static List<CampaignDef> LoadedUserCampaigns(CampaignProfile p) =>
        p.UserCampaignList.Select(n => UserCampaigns.FirstOrDefault(c => c.InternalName.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .OfType<CampaignDef>().ToList();

    /// <summary>
    /// Load Campaign's result (007f8c30, button result 2 → 0076f560): a campaign already in the progress list moves to its
    /// end, any other is appended; the list is written back (0076f230) — only entries still installed, as the list was
    /// rebuilt from the file with that filter.
    /// </summary>
    public static void TakeInUserCampaign(CampaignProfile p, CampaignDef c)
    {
        var names = LoadedUserCampaigns(p).Select(x => x.InternalName).Where(n => !n.Equals(c.InternalName, StringComparison.OrdinalIgnoreCase)).ToList();
        names.Add(c.InternalName);
        p.UserCampaignList = names;
        p.Save();
    }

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
        var session = AdventureSession.Start(m.MapPath.Length > 0 ? m.MapPath : m.MapId, seed, difficulty: CampaignMenu.Difficulty, campaign: true, campaignExtras: extras);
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

    /// <summary>What the mission-won handler (00693370) decided for the screen after the results window.</summary>
    enum After { Missions, NextMission, CampaignList, CampaignListWithMessage, MainPanel }
    static After _after = After.Missions;

    /// <summary>
    /// 00693370's two passes over the set: campaigns open (set vf 0x10 = 0050a350) counted up to and including the first
    /// one not completed (vf 8); taken before and after the win's progress update.
    /// </summary>
    static int OpenCount(IReadOnlyList<CampaignDef> set, CampaignProfile p)
    {
        int n = 0;
        foreach (var c in set)
        {
            if (IsUnlocked(c, p)) n++;
            if (!p.IsCampaignCompleted(c)) break;
        }
        return n;
    }

    /// <summary>
    /// Called when the active mission's game ends (00693370, player 1 in state 2 = won): records progress and carries
    /// heroes forward (CCampaign vf 0x24 = 0045fab0), keeps the mission's record (day counter, difficulty) and, with the
    /// campaign completed, its Hall of Fame result (0068a6a0 → 0068e970); then decides where the menu goes (see Continue).
    /// A lost mission goes back to the campaign's mission list (state 5).
    /// </summary>
    public static void OnMissionEnded(bool won)
    {
        if (Active is not { } a) return;
        var p = CampaignProfile.Current;
        _after = After.Missions;
        HallOfFame.Pending = null;
        if (!won) return;
        var set = UserCampaigns.Contains(a.Campaign) ? UserCampaigns : Campaigns;
        int before = OpenCount(set, p);
        p.MarkCompleted(a.Campaign.InternalName, a.Mission.Index);
        p.MissionRecords[CampaignProfile.CarryKey(a.Campaign.InternalName, a.Mission.Index)] =
            new CampaignProfile.MissionRecord { Days = a.Session.S.Day - 1, Difficulty = a.Session.S.Difficulty };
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
        int after = OpenCount(set, p);

        bool shown = p.IsCampaignCompleted(a.Campaign) && RecordHallOfFame(a.Campaign, p);
        if (a.Mission.Index + 1 < a.Campaign.Missions.Count)
        {
            // The next mission is selected on the mission submenu (0069b6b0) and +0x50 set. Without a Hall of Fame result
            // the menu state is left as it was (no 00695290 call): ours opens the next mission's PWL screen (no reader of
            // +0x50 was found). With one — a replayed mission of a completed campaign whose result stays — 0068a200 queues
            // the Hall of Fame and the menu goes to state 5, the campaign's mission list.
            _after = shown ? After.Missions : After.NextMission;
            return;
        }
        int index = set.ToList().IndexOf(a.Campaign);
        if (index + 1 < set.Count)
            _after = after > before || a.Campaign.UserCampaign ? After.CampaignListWithMessage : After.CampaignList;
        else if (a.Campaign.UserCampaign)
            _after = After.CampaignListWithMessage;
        else
        {
            // The set's last campaign: state 7 (no submenu) and no Hall of Fame screen (0068a200 is not called there).
            _after = After.MainPanel;
            HallOfFame.Pending = null;
        }
    }

    /// <summary>
    /// The campaign's Hall of Fame result (0068e970): every mission must be completed and have its map tag and map; the
    /// points are the sum of each mission's (0068d470 → 0068d3e0: its record's days and difficulty, its map's size), the
    /// days their sum; the entry is the campaign (prefix CampaignPrefix, or UserCampaignPrefix for a UserCampaign
    /// (+0xb8, vf 0xc), and the campaign's name). Returns whether the result stays (0068d9e0 ≥ 0).
    /// </summary>
    static bool RecordHallOfFame(CampaignDef c, CampaignProfile p)
    {
        var hof = HallOfFame.Data;
        int points = 0, days = 0;
        var sizes = new List<int>();
        foreach (var m in c.Missions)
        {
            if (!p.IsCompleted(c.InternalName, m.Index) || m.MapTag.Length == 0 || !Game.Instance.Fs.Exists(m.MapTag)) return false;
            var tag = Game.Instance.Xdb.Load(m.MapTag).Root;
            int tx = int.TryParse((string?)tag?.Element("TileX"), out var x) ? x : 0, ty = int.TryParse((string?)tag?.Element("TileY"), out var y) ? y : 0;
            // A missing record reads as 0 days, world difficulty 0 (00a33780: UI normal).
            var r = p.MissionRecords.GetValueOrDefault(CampaignProfile.CarryKey(c.InternalName, m.Index)) ?? new CampaignProfile.MissionRecord { Difficulty = 1 };
            sizes.Add(hof.SizeOf(tx, ty));
            points += hof.Points(r.Days, sizes[^1], r.Difficulty);
            days += r.Days;
        }
        var entry = new HallOfFame.Entry
        {
            Name = Profiles.ProfileManager.CurrentName, Days = days, Points = points, Campaign = true,
            Info = c.UserCampaign ? hof.UserCampaignPrefix : hof.CampaignPrefix, Scenario = c.Name,
        };
        // The entry's default results: the campaign's own when UseCustomHallOfFameResults is set and its list is not
        // empty (0068e180 → 0068d810), else UIGameRoot's CampaignDefaultResults; the entry's maps are taken as the missions'.
        var items = c.UseCustomHallOfFameResults && c.CustomHallOfFameResults.Count > 0 ? c.CustomHallOfFameResults : hof.CampaignDefaults;
        var defaults = hof.DefaultResults(items, sizes, true, entry.Info, entry.Scenario);
        if (HallOfFame.Record(entry, defaults) is not (var rank and >= 0)) return false;
        HallOfFame.Pending = (true, HallOfFame.LabelOf(entry), rank);
        return true;
    }

    /// <summary>
    /// After the results window (00693370): a won mission with a next one → that mission's PWL screen; the campaign's
    /// last mission → the campaign list (state 0xc), with the New Campaign / Campaign Complete box when the win opened
    /// another campaign of the set or the campaign is a UserCampaign, or — for the set's last standard campaign — the
    /// main menu without a submenu (state 7); a lost mission → the campaign's mission list (state 5). A Hall of Fame
    /// result opens the Hall of Fame first (0068a200 is queued before the main menu, 00693160).
    /// </summary>
    public static void Continue(Node host, bool won)
    {
        var a = Active;
        Active = null;
        if (a != null && won && _after == After.NextMission)
        {
            OpenPwl(host, a.Campaign.InternalName, a.Mission.Index + 1);
            return;
        }
        if (a != null)
        {
            switch (_after)
            {
                case After.Missions:
                    CampaignMenu.OpenMissionsOf = a.Campaign.InternalName;
                    break;
                case After.CampaignList:
                case After.CampaignListWithMessage:
                    CampaignMenu.OpenOnStart = true;
                    CampaignMenu.OpenUserList = UserCampaigns.Contains(a.Campaign);
                    CampaignMenu.PendingCompletionMessage = _after == After.CampaignListWithMessage;
                    break;
            }
            if (HallOfFame.Pending != null) MainMenu.ReturnScreen = "halloffame";
        }
        host.GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    }
}
