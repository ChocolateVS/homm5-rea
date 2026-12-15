using Xunit.Abstractions;

namespace H5.AdvNet.Tests.Soak;

/// <summary>
/// Headless multiplayer soak (see SoakRun). The facts are short; a long run:
///   H5_SOAK=Maps/Multiplayer/A2M1:2:21,Maps/Multiplayer/X:4:14 dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~Soak.SoakTests.Configured
/// (map:players:days[:mode...], comma-separated; H5_SOAK_SERVER=host:port plays on a running h5server instead; modes pest (default), simul (stock policy), seq, ghost, quick, adj, scripts (ScriptsOnEveryMap), fast; H5_SOAK_SEED picks the bot seed).
/// </summary>
/// <remarks>
/// One class per long fact: xunit runs the classes side by side and the facts of one class one after the other, and
/// the three facts together (160 s) were the longest thing in the whole suite. A SoakRun shares nothing with another:
/// its own server on a free port, its own save folder, its own save sink.
/// </remarks>
public class SoakTests(ITestOutputHelper output)
{
    internal static async Task Run(SoakPlan plan, ITestOutputHelper output)
    {
        await using var run = new SoakRun(plan);
        try { await run.RunAsync(); }
        finally { output.WriteLine(run.Report()); }
        Assert.True(run.Problems.Count == 0, string.Join("\n", run.Problems.Take(40)));
    }

    Task Run(SoakPlan plan) => Run(plan, output);

    [Fact]
    public Task TwoPlayersSimultaneousPest() => Run(new SoakPlan(Env.TestMap, 2, 5));

    [SkippableFact]
    public async Task Configured()
    {
        var spec = Require.OptIn("H5_SOAK", "map:players:days[,…] soak plans");
        ulong seed = ulong.TryParse(Environment.GetEnvironmentVariable("H5_SOAK_SEED"), out var s) ? s : 1;
        foreach (var item in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = item.Split(':');
            var plan = new SoakPlan(p[0], int.Parse(p[1]), int.Parse(p[2]))
                { Seed = seed, SaveDay = 4, DisconnectDay = 3, Server = Environment.GetEnvironmentVariable("H5_SOAK_SERVER") };
            foreach (var mode in p.Skip(3))
                plan = mode switch
                {
                    "pest" => plan,
                    "simul" => plan with { Pest = false },
                    "seq" => plan with { Simultaneous = false, Pest = false },
                    "ghost" => plan with { Simultaneous = false, Pest = false, Ghost = true },
                    "quick" => plan with { QuickCombat = true },
                    "adj" => plan with { StartAdjacent = true },
                    "fast" => plan with { DeepCheck = false },
                    "scripts" => plan with { Scripts = true },
                    _ => throw new ArgumentException($"unknown soak mode {mode}"),
                };
            await Run(plan);
        }
    }
}

public class SoakServerSaveTests(ITestOutputHelper output)
{
    /// <summary>The server keeps the save (NetSaveStore): ordered, fetched, listed and resumed over the protocol.</summary>
    [Fact]
    public Task ServerSaveResumedAfterLeaving() => SoakTests.Run(new SoakPlan(Env.TestMap, 2, 4) { ServerSaves = true, SaveDay = 2, DisconnectDay = 0, DesyncDay = 0 }, output);
}

public class SoakServerRestartTests(ITestOutputHelper output)
{
    /// <summary>The server restarts during the game (shutdown snapshot); the players come back and resume it from its autosave.</summary>
    [Fact]
    public Task ServerRestartResumesTheRunningGame() => SoakTests.Run(new SoakPlan(Env.TestMap, 2, 4) { ServerSaves = true, Restart = true, SaveDay = 2, DisconnectDay = 0, DesyncDay = 0 }, output);
}
