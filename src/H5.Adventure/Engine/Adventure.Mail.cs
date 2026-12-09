using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// The marketplace's Mail page: send resources to another player (exe command vtable 00e0dafc, built by the mail model's
/// send 00627690 → 00627a60, serialized by 00440100: +0xc the sending player, +0x10 the receiving player, +0x14 the seven
/// amounts). <see cref="Amounts"/> are Purse-indexed (0 Wood … 6 Gold); the page sends one resource at a time.
/// </summary>
public sealed record SendResourcesCmd(int To, int[] Amounts) : AdvCommand;

/// <summary>
/// 00430a40: one resource a player received by mail — an announcement for <see cref="Player"/> (TEAM_RECEIVE_RESOURCE:
/// amount, resource, player = the sender).
/// </summary>
public sealed record TeamResourceReceived(int Player, int FromPlayer, int Resource, int Amount) : AdvEvent;

public sealed partial class Adventure
{
    /// <summary>
    /// The players the Mail page can send to (00627790): every player still in the game (vf 0x6c == 1) other than
    /// <paramref name="from"/>, in the players' order — allies and enemies alike.
    /// </summary>
    public List<int> MailRecipients(int from) =>
        S.Players.Where(p => p.Alive && p.Index != from).Select(p => p.Index).ToList();

    /// <summary>
    /// Execute 00430a40: both players still in the game (vf 0x6c == 1), the amounts non-negative (009d0750), not to
    /// oneself (00433cf0, taken as the identity test), and the sender's treasury minus the amounts non-negative
    /// (009d0ad0, 009d0750); then both treasuries are set (vf 0xdc: the sender's, then the receiver's plus the amounts,
    /// 009d0a60) and, per resource with a non-zero amount, the receiver gets a TEAM_RECEIVE_RESOURCE announcement.
    /// Refused, nothing changes. No turn or simultaneous-turn test.
    /// </summary>
    string? DoSendResources(SendResourcesCmd c)
    {
        var from = Current;
        if (c.Amounts is not { Length: 7 }) return "bad amounts";
        if (c.To < 0 || c.To >= S.Players.Count) return "no such player";
        var to = S.Players[c.To];
        if (!from.Alive || !to.Alive) return "player is out of the game";
        if (c.Amounts.Any(a => a < 0)) return "bad amounts";
        if (to == from) return "cannot send to oneself";
        for (int i = 0; i < 7; i++) if (from.Purse[i] - c.Amounts[i] < 0) return "not enough resources";
        var minus = c.Amounts.Select(a => -a).ToArray();
        for (int i = 0; i < 7; i++) { from.Purse[i] -= c.Amounts[i]; to.Purse[i] += c.Amounts[i]; }
        // vf 0xdc logs gains only (see LogPurseChange): the receiver's.
        LogPurseChange(to, (int[])c.Amounts.Clone());
        Emit(new ResourcesChanged(from.Index, minus, (int[])from.Purse.R.Clone()));
        Emit(new ResourcesChanged(to.Index, (int[])c.Amounts.Clone(), (int[])to.Purse.R.Clone()));
        for (int i = 0; i < 7; i++)
            if (c.Amounts[i] != 0) Emit(new TeamResourceReceived(to.Index, from.Index, i, c.Amounts[i]));
        return null;
    }
}
