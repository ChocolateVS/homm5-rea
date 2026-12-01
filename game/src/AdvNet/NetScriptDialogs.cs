using Godot;
using H5.AdvNet;
using H5Reborn.Adventure;

namespace H5Reborn.AdvNet;

/// <summary>
/// Network client: shows the map-script message / question / talk boxes the host routed to this player
/// (<see cref="AdventureNetReplica.ScriptDialogs"/>, from H5_Game.exe's per-player dialog log 00a7cd30) one at a time,
/// oldest first, with the same stock boxes as single player (ScriptUiBridge), and sends the answer back
/// (CRunScriptCallbackCmd, 0060ce60: yes / no; 0060cd10: OK).
/// </summary>
public partial class NetScriptDialogs : Node
{
    readonly AdvNetGame _net;
    readonly AdventureScreen _screen;
    readonly HashSet<int> _answered = new();
    int _showing = -1;

    public NetScriptDialogs(AdvNetGame net, AdventureScreen screen)
    {
        _net = net;
        _screen = screen;
        Name = "NetScriptDialogs";
    }

    public override void _Process(double delta)
    {
        if (_showing >= 0) return;
        var d = _net.Replica.ScriptDialogs.FirstOrDefault(x => !_answered.Contains(x.Id));
        if (d == null) return;
        _showing = d.Id;
        void Answer(bool yes)
        {
            if (_showing != d.Id) return;
            _answered.Add(d.Id);
            _showing = -1;
            _net.Answer(d.Id, yes);
        }
        if (OS.GetCmdlineUserArgs().Contains("--auto-answer-boxes")) { Answer(true); return; }
        switch (d.Kind)
        {
            case "question_box":
                AdvDialogs.YesNo(_screen.DialogLayer, "", d.Text, null, Answer);
                break;
            case "talk_box":
                AdvDialogs.Message(_screen.DialogLayer, d.Title ?? "", d.Text, d.Icon != null ? Game.Instance.LoadTexture(d.Icon) : null, () => Answer(true));
                break;
            default:
                AdvDialogs.Message(_screen.DialogLayer, "", d.Text, null, () => Answer(true));
                break;
        }
    }
}
