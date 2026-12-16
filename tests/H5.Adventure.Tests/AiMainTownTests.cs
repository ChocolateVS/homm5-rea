using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The computer player's main town (player +0x1d4, read by the build pass 009c5c60) for a map player without a MainTown:
/// the new game's start-town draw 00c9f7b0 stores its pick in the map player record's MainTown, kept here as
/// <see cref="PlayerState.DrawnStartTown"/> (saved).
/// </summary>
[Collection("adv")]
public class AiMainTownTests(Fixture f)
{
    [Fact]
    public void A_drawn_start_town_is_the_main_town_and_survives_a_save()
    {
        var map = f.Loader.Load(MapCatalog.Find(f.Fs, f.Install, "A2M1")!);
        foreach (var mp in map.Players) mp.MainTownUid = null;
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 0, 7)).Game;
        var drawn = g.S.Players.Where(x => x.DrawnStartTown >= 0).ToList();
        Assert.NotEmpty(drawn);
        var back = AdvState.Deserialize(g.S.Serialize());
        foreach (var p in drawn)
        {
            var main = OriginalAdventureAI.MainTown(g, p.Index);
            Assert.NotNull(main);
            Assert.Equal(p.DrawnStartTown, main!.Object);
            Assert.Equal(p.DrawnStartTown, back.Players.First(x => x.Index == p.Index).DrawnStartTown);
        }
    }

    [Fact]
    public void Old_saves_without_the_field_have_no_drawn_start_town()
    {
        Assert.Equal(-1, new PlayerState().DrawnStartTown);
    }
}
