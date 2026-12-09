using Godot;
using H5Reborn.Adventure;
using H5Reborn.Campaign;

namespace H5Reborn.Dev
{

/// <summary>
/// `--campaign-flow-check=CAMPAIGN,MISSION,WINS,DIR[,lose]`: plays the campaign flow off-screen. Opens the mission's PWL screen,
/// picks the first offered bonus and starts, wins the mission through the map script's Win() once the map is up,
/// closes the results window and goes on with the next mission's PWL screen — WINS times — then starts the mission after
/// that and quits. Screenshots of every PWL screen (bonus choice), map and results window go to DIR; the human player's
/// heroes (level, experience, skills) are printed at each map start ("[H5] flow: …") to check the carry-over. A Hall of
/// Fame screen or the main menu reached afterwards is captured too (`lose`: the first mission is lost with Loose();
/// `fail`: by failing its first open primary objective with SetObjectiveState, the engine's objectives ending it).
/// Run with APPDATA pointing at a scratch folder: the campaign progress is written to the profile.
/// `play` instead of `lose` (WINS 0): the mission is neither won nor quit; with `--adventure-autoplay` the AI plays it
/// (a long campaign soak test; `--adventure-quit-when-done` ends the run).
/// </summary>
public partial class CampaignFlowCheck : Node
{
    static string _campaign = "", _dir = "";
    static int _mission, _wins;
    static bool _lose, _play, _fail;
    int _pwls, _maps, _results;
    double _wait;
    Node? _seen;
    string _step = "";

    public static bool HandleArg(string arg)
    {
        if (!arg.StartsWith("--campaign-flow-check=")) return false;
        var p = arg["--campaign-flow-check=".Length..].Split(',');
        _campaign = p[0];
        _mission = int.Parse(p[1]);
        _wins = int.Parse(p[2]);
        _dir = p[3];
        _lose = p.Length > 4 && p[4] == "lose";
        _play = p.Length > 4 && p[4] == "play";
        _fail = p.Length > 4 && p[4] == "fail";
        Callable.From(() =>
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            tree.Root.AddChild(new CampaignFlowCheck { Name = "CampaignFlowCheck" });
            CampaignFlow.OpenPwl(tree.Root, _campaign, _mission);
        }).CallDeferred();
        return true;
    }

    static T? FindNode<T>(Node n) where T : class
    {
        if (n is T t) return t;
        foreach (var c in n.GetChildren())
            if (FindNode<T>(c) is { } f) return f;
        return null;
    }

    void Shot(string name)
    {
        if (GetViewport().GetTexture()?.GetImage() is { } img && !img.IsEmpty())
            img.SavePng(System.IO.Path.Combine(_dir, name + ".png"));
        GD.Print($"[H5] flow: shot {name}");
    }

    public override void _Process(double delta)
    {
        _wait += delta;
        var root = GetTree().Root;
        if (FindNode<MissionResultsScreen>(root) is { } res)
        {
            if (_seen != res) { _seen = res; _wait = 0; }
            if (_wait < 2) return;
            Shot($"results_{++_results}");
            _seen = null;
            res.DevClose();
            return;
        }
        if (FindNode<PwlScreen>(root) is { } pwl)
        {
            if (_seen != pwl) { _seen = pwl; _wait = 0; _step = ""; }
            if (pwl.DevChoosing && _step == "" && _wait > 1)
            {
                Shot($"pwl_{++_pwls}");
                _step = "started";
                pwl.DevAutoStart();
            }
            else if (pwl.DevWaitingForKey) pwl.DevAutoStart();
            return;
        }
        if (_results > 0 && FindNode<Profiles.HallOfFameScreen>(root) is { } hof)
        {
            if (_seen != hof) { _seen = hof; _wait = 0; }
            if (_wait < 3) return;
            Shot("halloffame");
            _seen = null;
            hof.DevClose();
            return;
        }
        if (_results > 0 && FindNode<Ui.Screens.MainMenuScreen>(root) is { } menu)
        {
            // The campaign's last mission: back to the campaign list (with the New Campaign box when completed).
            if (_seen != menu) { _seen = menu; _wait = 0; }
            if (_wait < 3) return;
            Shot("menu");
            GetTree().Quit();
            return;
        }
        if (FindNode<AdventureScreen>(root) is { } adv && adv.IsInsideTree())
        {
            if (_seen != adv) { _seen = adv; _wait = 0; _step = ""; }
            if (_step == "" && _wait > 6)
            {
                _step = "shot";
                _maps++;
                var a = CampaignFlow.Active;
                GD.Print($"[H5] flow: map {_maps} {a?.Campaign.InternalName} mission {a?.Mission.Index} ({a?.Mission.MapId}) bonus {a?.BonusIndex}");
                var s = adv.Session;
                foreach (var h in s.S.Heroes.Where(h => h.Alive && h.Owner == s.Human.Index))
                    GD.Print($"[H5] flow:   hero {h.DefId} level {h.Level} exp {h.Experience} skills {h.Skills.Count}"
                             + $" perks {h.Perks.Count} spells {h.Spells.Count} artifacts {h.Artifacts.Count(x => x != null)}");
                Shot($"map_{_maps}");
                if (_play) return;
                if (_maps > _wins && !((_lose || _fail) && _maps == 1)) { GetTree().Quit(); return; }
                if (adv.GetNodeOrNull<ScriptUiBridge>("ScriptUiBridge")?.Host is { } host)
                {
                    var open = (s.S.Objectives ?? new()).FirstOrDefault(o => o.Player == s.Human.Index && o.Def >= 0 && !o.Secondary && o.Name.Length > 0 && o.State is 1 or 2);
                    string call = _fail && open != null ? $"SetObjectiveState('{open.Name}', OBJECTIVE_FAILED)" : _lose ? "Loose()" : "Win()";
                    GD.Print($"[H5] flow: {call}");
                    host.L.DoString(call, "flow");
                }
                else GD.Print("[H5] flow: no script host");
            }
        }
    }
}

}

namespace H5Reborn.Campaign
{
public partial class PwlScreen
{
    internal bool DevChoosing => _phase == Phase.Choose;
    internal bool DevWaitingForKey => _phase == Phase.PressKey;

    /// <summary>Dev (CampaignFlowCheck): as `--pwl-autostart` from now on.</summary>
    internal void DevAutoStart()
    {
        if (_phase == Phase.PressKey) { (GetParent() is CanvasLayer layer ? (Node)layer : this).QueueFree(); return; }
        _autostart = true;
        if (_phase != Phase.Choose) return;
        if (_bonusSlots.Count > 0) Select(_bonusSlots[0]);
        Start();
    }
}

public partial class MissionResultsScreen
{
    internal void DevClose() => Close();

    /// <summary>
    /// `--mission-results-dev=RIGHT,SLOT,hero|town`: once the window is up, presses RightScrollButton RIGHT times and shows
    /// the tooltip of slot SLOT's hero or town icon (as a held right button does), for off-screen screenshots.
    /// </summary>
    partial void DevCheck()
    {
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--mission-results-dev=")) is not { } arg) return;
        var p = arg["--mission-results-dev=".Length..].Split(',');
        int right = int.Parse(p[0]), slot = p.Length > 1 ? int.Parse(p[1]) : -1;
        bool town = p.Length > 2 && p[2] == "town";
        for (int i = 0; i < right; i++) Bus.Send("right_scroll_button_click");
        GD.Print($"[H5] results: entries {_panel.Count} slots {_slots.Count} offset {_panelOffset}"
                 + $" left {Find("LeftScrollButton")?.Enabled} right {Find("RightScrollButton")?.Enabled}");
        if (slot < 0 || slot >= _slots.Count || slot + _panelOffset >= _panel.Count) return;
        var e = _panel[slot + _panelOffset];
        var node = town ? _slots[slot].Town : _slots[slot].Hero;
        if (node != null)
            Callable.From(() => ShowTooltip(node, town ? (null, e.TownState) : (e.HeroState, null), new Vector2(32, 32))).CallDeferred();
    }
}
}

namespace H5Reborn.Profiles
{
public partial class HallOfFameScreen
{
    internal void DevClose() => _close();
}
}
