using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>The "may this fight be a quick combat" test of the fight commands (H5_Game.exe 00c1ef30) and the garrison's
/// CollectableArmy (holder vf 0x24 = 00ca45d0, capture 00ca4480).</summary>
[Collection("adv")]
public class GarrisonFlagsTests(Fixture f)
{
    static (Engine.Adventure g, HeroState mine, HeroState other) Game(Fixture f)
    {
        var g = f.NewGame("A2M11");
        var mine = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var other = g.S.Heroes.First(x => x.Alive && x.Owner >= 0 && x.Owner != mine.Owner);
        foreach (var p in g.S.Players) p.Human = p.Index == mine.Owner;
        return (g, mine, other);
    }

    [Fact]
    public void TheOptionTheAttackerAndExactlyOneHumanSide()
    {
        var (g, mine, other) = Game(f);
        var monster = g.Map.Objects.First(o => o.Kind == ObjectKind.Monster);
        var pb = new PendingBattle { AttackerHero = mine.Id, DefenderObject = monster.Index };
        Assert.False(g.QuickCombatAllowed(pb, false));
        Assert.True(g.QuickCombatAllowed(pb, true));
        // A computer attacking a neutral: no human side.
        Assert.False(g.QuickCombatAllowed(new PendingBattle { AttackerHero = other.Id, DefenderObject = monster.Index }, true));
        // Human against computer either way; two humans fight it out.
        var duel = new PendingBattle { AttackerHero = mine.Id, DefenderHero = other.Id };
        Assert.True(g.QuickCombatAllowed(duel, true));
        Assert.True(g.QuickCombatAllowed(new PendingBattle { AttackerHero = other.Id, DefenderHero = mine.Id }, true));
        Assert.False(g.QuickCombatAllowed(duel, true, _ => true));
        // A building's guards (00432fe0 passes no target) and the virtual town attack (00433a30 → 00854390).
        Assert.True(g.QuickCombatAllowed(new PendingBattle { AttackerHero = mine.Id }, true));
        Assert.False(g.QuickCombatAllowed(new PendingBattle { AttackerHero = mine.Id, VirtualTown = new TownState() }, true));
    }

    [Fact]
    public void TheFlagsOfTheHeroesTheTownTheMonsterAndTheGarrison()
    {
        var (g, mine, other) = Game(f);
        MapObject HeroObject(HeroState h)
        {
            if (g.Map.Objects.Find(o => o.Kind == ObjectKind.Hero && o.Hero?.Shared?.Id == h.DefId) is { } o) return o;
            o = new MapObject { Index = g.Map.Objects.Count, Kind = ObjectKind.Hero, Hero = new H5.Core.Data.HeroInstance { Shared = g.Core.Heroes[h.DefId] } };
            g.Map.Objects.Add(o);
            return o;
        }
        void Check(PendingBattle pb, MapObject flagged)
        {
            flagged.Props.Remove("AllowQuickCombat");
            Assert.True(g.QuickCombatAllowed(pb, true));
            flagged.Props["AllowQuickCombat"] = "true";
            Assert.True(g.QuickCombatAllowed(pb, true));
            flagged.Props["AllowQuickCombat"] = "false";
            Assert.False(g.QuickCombatAllowed(pb, true));
            flagged.Props["AllowQuickCombat"] = "true";
        }
        var monster = g.Map.Objects.First(o => o.Kind == ObjectKind.Monster);
        var garrison = g.Map.Objects.First(o => o.Kind == ObjectKind.Garrison);
        var town = g.S.Towns.First(t => t.Owner == other.Owner);
        var townObject = g.Map.Objects.Find(o => o.Index == town.Object)!;
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderObject = monster.Index }, monster);
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderObject = garrison.Index }, garrison);
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderObject = monster.Index }, HeroObject(mine));
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderHero = other.Id }, HeroObject(other));
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderObject = town.Object }, townObject);
        // A hero inside a town answers for the town and for the other hero there (hero vf 0x54 → town vf 0x104 / vf 0x18).
        other.InTown = town.Object;
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderHero = other.Id }, townObject);
        Check(new PendingBattle { AttackerHero = mine.Id, DefenderObject = town.Object }, HeroObject(other));
        // The flag of another kind of object is not asked.
        var mine2 = g.Map.Objects.First(o => o.Kind == ObjectKind.Mine);
        mine2.Props["AllowQuickCombat"] = "false";
        Assert.True(g.QuickCombatAllowed(new PendingBattle { AttackerHero = mine.Id, DefenderObject = mine2.Index }, true));
    }

    [Fact]
    public void AGarrisonsArmyIsCollectableByItsOwnersHeroWhenTheMapSaysSoOrAfterACapture()
    {
        var (g, mine, other) = Game(f);
        var garrison = g.Map.Objects.First(o => o.Kind == ObjectKind.Garrison);
        var os = g.S.Obj(garrison.Index);
        os.Owner = mine.Owner;
        garrison.Props["CollectableArmy"] = "true";
        Assert.True(g.GarrisonArmyCollectable(garrison.Index, mine));
        Assert.False(g.GarrisonArmyCollectable(garrison.Index, other));   // not the owner's hero
        garrison.Props["CollectableArmy"] = "false";
        Assert.False(g.GarrisonArmyCollectable(garrison.Index, mine));
        // Another kind of holder has no such test.
        Assert.True(g.GarrisonArmyCollectable(g.Map.Objects.First(o => o.Kind == ObjectKind.Mine).Index, mine));

        // Captured by a player who is no ally of the owner: collectable from then on (00ca4480).
        int myTeam = g.S.Players.First(p => p.Index == mine.Owner).Team;
        os.Owner = g.S.Players.FirstOrDefault(p => p.Team != myTeam)?.Index ?? -1;
        os.Guards.Clear();
        Array.Fill(os.Army, null);
        mine.InTown = -1; mine.Garrisoned = false;
        mine.MovePoints = mine.MaxMovePoints = 4000;
        var cell = garrison.FirstActiveTile;
        var fl = g.Map.Floor(cell.Floor)!;
        var from = new[] { (0, 1), (0, -1), (1, 0), (-1, 0) }.Select(d => cell.Offset(d.Item1, d.Item2))
            .First(t => fl.InBounds(t.X, t.Y) && !fl.IsBlocked(t.X, t.Y) && !g.ObjectsAtTile(t).Any());
        mine.Pos = from;
        g.S.CurrentPlayer = g.S.Players.FindIndex(p => p.Index == mine.Owner);
        var r = g.Apply(new MoveHeroCmd(mine.Id, cell) { Player = mine.Owner });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(mine.Owner, os.Owner);
        Assert.True(os.ArmyCollectable);
        Assert.True(g.GarrisonArmyCollectable(garrison.Index, mine));
    }
}
