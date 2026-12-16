using H5.Adventure.Engine;

namespace H5.AdvNet.Tests;

/// <summary>
/// The light, screenless variant of the netplay soak (tools/dev/netplay.sh): the soak bot's network turn
/// (SimpleAdventureBot.PlayNetworkTurnSteps) on each client's copy, one command per host answer, for several days with
/// two players. Every turn must end, no copy may desync, and a level-up gained outside a turn is answered at once.
/// </summary>
public class NetBotTests
{
    [Theory]
    [InlineData("A2M1", false, false)]
    [InlineData("A1S1", true, true)]
    public void TwoClientsPlaySeveralDaysWithTheNetworkBot(string map, bool simultaneous, bool pest)
    {
        var h = new Harness(2, s => { s.Map = map; s.QuickCombat = true; s.SimultaneousTurns = simultaneous; s.Pest = pest; });
        var bot = new SimpleAdventureBot();
        int sent = 0, refused = 0;
        int startDay = h.Session.Game.S.Day;
        for (int round = 0; round < 400 && h.Session.Game.S.Day < startDay + 4; round++)
        {
            bool moved = false;
            for (int side = 0; side < 2; side++)
            {
                var c = h.Clients[side];
                // owed level-ups first, in or out of turn (the box opens at once)
                foreach (var hero in c.View.Heroes.Where(x => x.Alive && x.Owner == c.MyPlayer && x.PendingLevelUps.Count > 0).ToList())
                {
                    Assert.True(h.Send(side, AdvNetCommands.Adv(new ChooseLevelUpCmd(hero.Id, 0))), string.Join("; ", h.Rejections));
                    moved = true;
                }
                if (!c.IsMyTurn) continue;
                if (c.View.Choice != null) { h.Send(side, AdvNetCommands.Adv(new AnswerChoiceCmd(true))); moved = true; continue; }
                int dayBefore = c.View.Day;
                var game = c.Game; var before = game.CommandSink;
                game.CommandSink = cmd =>
                {
                    sent++;
                    if (!h.Send(side, AdvNetCommands.Adv(cmd))) refused++;
                    return new AdvResult { Ok = true };
                };
                try { foreach (var _ in bot.PlayNetworkTurnSteps(() => c.Game, c.MyPlayer)) { if (c.View.Choice != null || !c.IsMyTurn) break; } }
                finally { game.CommandSink = before; }
                if (c.IsMyTurn && c.View.Choice == null && c.View.Heroes.All(x => x.Owner != c.MyPlayer || x.PendingLevelUps.Count == 0))
                    Assert.True(h.Send(side, AdvNetCommands.Adv(new EndTurnCmd())), $"day {dayBefore}: " + string.Join("; ", h.Rejections));
                moved = true;
            }
            if (!moved) h.Tick(1000);
            Assert.False(h.Clients[0].Desynced, "client 0 desynced");
            Assert.False(h.Clients[1].Desynced, "client 1 desynced");
        }
        Assert.True(h.Session.Game.S.Day >= startDay + 4, $"stalled on day {h.Session.Game.S.Day}: {string.Join("; ", h.Rejections.TakeLast(5))}");
        Assert.True(sent > 10, $"only {sent} commands sent");
        Assert.True(refused * 4 < sent, $"{refused} of {sent} commands refused: {string.Join("; ", h.Rejections.TakeLast(5))}");
    }
}
