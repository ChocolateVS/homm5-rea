using H5.Adventure.State;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// MMH55's AI cheat bonus (H55_WeeklyEvents, H55-Core.lua 5614–5660; docs/mmh55/COVERAGE.md §6): in a game whose mode
/// is not "casual" (H55_GameMode ≠ 0) a computer player gets, each week, extra gold in its weekly payout
/// (round(growthcoef · (0.5 + 0.5 · towns) · 20000)) and extra creatures in its towns' built dwellings
/// (round(growthcoef · growth)), growthcoef = difficulty · map size · timer · AICheatMode coefficients. Absent 5.5
/// install: returns early.
/// </summary>
public class Mmh55AiCheatTests(Mmh55Install m) : IClassFixture<Mmh55Install>
{
    [Fact]
    public void ComputerPlayersGetTheWeeklyCheatGoldAndCreatures()
    {
        if (!m.Present) return;
        var (g, host) = m.Start("Maps/Multiplayer/A2M1", noMapScriptCheck: true);
        var ai = g.S.Towns.FirstOrDefault(t => t.Owner >= 0 && g.Player(t.Owner) is { Human: false });
        Assert.NotNull(ai);
        int player = ai!.Owner + 1;
        var town = g.Map.Objects[ai.Object].Name;
        ai.Built["TB_DWELLING_1"] = 1;
        host.L.DoString($@"H55_GameMode = 1; H55T_AI = H55_IsThisAIPlayer({player});
            H55T_RACE = H55_GetTownRace(""{town}""); H55T_CR = H55_Creatures[H55T_RACE][1][1];", "test");
        Assert.Equal(1, host.L.GetGlobal("H55T_AI").N);

        (double Gold, double Dwelling) Week(int mode)
        {
            host.L.DoString($@"H55_AICheatMode = {mode};
                H55T_G0 = H55_GlobalWeeklyGoldPayout[{player}]; H55T_D0 = GetObjectDwellingCreatures(""{town}"", H55T_CR);
                H55_WeeklyEvents({player});
                H55T_DG = H55_GlobalWeeklyGoldPayout[{player}] - H55T_G0;
                H55T_DD = GetObjectDwellingCreatures(""{town}"", H55T_CR) - H55T_D0;", "test");
            host.Tick();
            return (host.L.GetGlobal("H55T_DG").N, host.L.GetGlobal("H55T_DD").N);
        }

        var off = Week(0);
        var on = Week(4);
        Assert.Empty(Mmh55Install.OwnErrors(host));
        host.L.DoString($@"H55_AICheatMode = 4;
            local c = H55_AIDifficultyCoef() * (H55_AIMapSizeCoef() * H55_AITimerCoef() * H55_AICheatSetting());
            H55T_EG = math.round(c * ((0.5 + 0.5 * table.length(H55_GetPlayerTowns({player}))) * 20000));
            H55T_ED = math.round(c * H55_CreaturesGrowth[H55T_RACE][1]);", "test");
        double expGold = host.L.GetGlobal("H55T_EG").N, expDwell = host.L.GetGlobal("H55T_ED").N;
        Assert.True(expGold > 0 && expDwell > 0, $"{expGold} {expDwell}");
        Assert.Equal(off.Gold + expGold, on.Gold);
        Assert.Equal(off.Dwelling + expDwell, on.Dwelling);

        // A human player's week has no cheat part.
        int human = g.S.Heroes.First(h => h.Alive && h.Owner >= 0 && g.Player(h.Owner) is { Human: true }).Owner + 1;
        host.L.DoString($"H55T_H = H55_IsThisAIPlayer({human})", "test");
        Assert.Equal(0, host.L.GetGlobal("H55T_H").N);
    }
}
