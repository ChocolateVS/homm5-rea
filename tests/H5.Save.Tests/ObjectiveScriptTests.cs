using H5.Adventure.Engine;
using H5.Core.Xdb;
using H5.Adventure.Map;
using H5.Scripting.Runtime;

namespace H5.Save.Tests;

/// <summary>
/// A map's objectives are the engine's (Adventure.Objectives): SetObjectiveState (005d89e0 → 00c60350) changes the
/// engine objective, the scripts' copy follows, and a failed primary objective loses the player (00aff1b0).
/// </summary>
[Collection("save")]
public class ObjectiveScriptTests(Fixture f)
{
    (H5.Adventure.Engine.Adventure G, AdventureScripting Host) Run(string script)
    {
        // A2C1M1: obj1.. are MANUAL primaries, initially unknown.
        var (files, map) = f.Open("A2C1M1");
        var g = H5.Adventure.Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 1, 3)).Game;
        var host = AdventureScripting.Create(g, files, new EnumTables(f.Fs), new SharedCatalog(new XdbLoader(f.Fs)));
        host.AutoAnswerUi = true;
        host.Start(null, script);
        // (MMH55's own startup scripts may report errors of their own on this setup.)
        Assert.DoesNotContain(host.Errors, e => e.Contains("bjective"));
        return (g, host);
    }

    [Fact]
    public void ScriptedObjectiveStatesDriveTheEngine()
    {
        var (g, host) = Run("SetObjectiveState('obj1', OBJECTIVE_ACTIVE) SetObjectiveState('obj2', OBJECTIVE_ACTIVE) SetObjectiveState('obj2', OBJECTIVE_COMPLETED)");
        var o1 = g.Objective("obj1", 0)!;
        Assert.Equal(H5.Adventure.Engine.Adventure.ObjActive, o1.State);
        Assert.True(o1.Visible);
        Assert.Equal(H5.Adventure.Engine.Adventure.ObjCompleted, g.Objective("obj2", 0)!.State);
        Assert.Equal(H5.Adventure.Engine.Adventure.ObjCompleted, host.World.Objectives[ScriptWorld.ObjectiveKey("obj2", 0)].State);
        Assert.True(g.S.Players[0].Alive);
        Assert.False(g.S.Finished);   // obj1 is still open
    }

    [Fact]
    public void AScriptedFailedPrimaryLosesThePlayer()
    {
        var (g, _) = Run("SetObjectiveState('obj1', OBJECTIVE_ACTIVE) SetObjectiveState('obj1', OBJECTIVE_FAILED)");
        Assert.Equal(H5.Adventure.Engine.Adventure.ObjFailed, g.Objective("obj1", 0)!.State);
        Assert.False(g.S.Players[0].Alive);
    }
}
