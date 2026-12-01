using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat.Tests;

/// <summary>
/// The storm field shot penalty, Flamewave's shares and Manoeuvre's answer, traced in H5_Game.exe
/// (docs/rules/audit/combat_x87.md: "Storm field shot penalty", "Flamewave shares", "Manoeuvre shot").
/// </summary>
[Collection("game")]
public class CombatX87GapTests(GameDataFixture f)
{
    static ApplyResult Use(Battle b, Unit u, string ability, Cell cell)
    {
        b.State.Active = u.Id;
        return b.Apply(new UseAbilityCmd(u.Id, ability) { Side = u.Side, Cell = cell });
    }

    /// <summary>
    /// 00c99420: the field keeps count · trunc(chop(chop(PerCreature · 100) + 0.5)) points; 008a4b70 sums the fields
    /// over a stack, capped at trunc(chop(chop(Max + 0.001) · 100)); 00a5931c multiplies a ranged strike by
    /// chop(1 − chop(n · 0.01f)) — both sides' shooters, melee untouched.
    /// </summary>
    [Fact]
    public void StormFieldScalesShotsByItsPenaltyPoints()
    {
        var b = f.Duel("CREATURE_STORM_LORD", 7, "CREATURE_ARCHER", 200, 1, new Cell(2, 5), new Cell(10, 5));
        b.Begin();
        var (lord, archer) = (b.State.Units[0], b.State.Units[1]);
        var hit = () => new Battle.Hit { Kind = AttackKind.Ranged, FixedRoll = 3 };
        var blow = () => new Battle.Hit { Kind = AttackKind.Melee, FixedRoll = 3 };
        Assert.True(Use(b, lord, Ab.CallStorm, new Cell(10, 5)).Ok);
        Assert.True(archer.Alive);
        var fields = b.State.Fields.ToList();
        b.State.Fields.Clear();
        int plainShot = b.ComputeDamage(archer, lord, hit(), true), plainBlow = b.ComputeDamage(archer, lord, blow(), false);
        b.State.Fields.AddRange(fields);
        float per = (float)f.Db.Stats.Get("combat/Creatures/Academy/CallStorm_ShootPenaltyPerCreature", 0.01);
        float max = (float)f.Db.Stats.Get("combat/Creatures/Academy/CallStorm_MaxShootPenalty", 0.9);
        int points = 7 * (int)X87.Add(X87.Mul(per, 100f), 0.5f);
        int n = Math.Min(points, (int)X87.Mul(X87.Add(max, 0.001f), 100f));
        Assert.Equal(n, b.StormShotPenalty(archer));
        Assert.Equal(0, b.StormShotPenalty(lord));
        Assert.True(n > 0);
        Assert.True(b.ComputeDamage(archer, lord, hit(), true) < plainShot);
        Assert.Equal(plainBlow, b.ComputeDamage(archer, lord, blow(), false));
    }

    /// <summary>
    /// FUN_00a5d8d0: the wave starts on the first ring-1 cell round the attacker that the target covers and widens by one
    /// ring cell per side and row (1, 3, 5, …); FUN_00a62030 gives every victim chop(1 / d), d the footprint gap.
    /// </summary>
    [Fact]
    public void FlamewaveWidensAlongTheRingsAndSharesByDistance()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_PEASANT", 10, 1, new Cell(4, 5), new Cell(5, 5));
        b.State.Obstacles.Clear();
        b.Begin();
        var (a, t) = (b.State.Units[0], b.State.Units[1]);
        var cells = b.FlamewaveCells(a, t);
        int length = (int)f.Db.Stats.Get("combat/Creatures/Fortress/FlameWave_WaveLength", 5);
        Assert.Equal(length * length, cells.Count);              // 1 + 3 + 5 + … + (2L − 1)
        Assert.Equal(new Cell(5, 5), cells[0]);
        Assert.Equal(new[] { new Cell(6, 4), new Cell(6, 5), new Cell(6, 6) }, cells.Skip(1).Take(3).OrderBy(c => c.Y).ToArray());
        Assert.Equal(0.5f, X87.Div(1.0, Battle.ExeFootprintDistance(new Cell(4, 5), 1, new Cell(6, 5), 1)));
        Assert.Equal(MathF.BitDecrement(1f / 3f), X87.Div(1.0, 3));
    }

    /// <summary>
    /// FUN_00a629b0 @ 00a62e1b → FUN_00a646b0: after the run the centaurs answer with the ordinary retaliation, ranged
    /// (ability 0x6e and able to shoot) — no half-damage factor.
    /// </summary>
    [Fact]
    public void ManoeuvreAnswersWithAnOrdinaryRetaliationShot()
    {
        var b = f.Duel("CREATURE_PEASANT", 10, "CREATURE_CENTAUR", 10, 1, new Cell(10, 5), new Cell(8, 5));
        b.State.Obstacles.Clear();
        b.Begin();
        var (a, t) = (b.State.Units[0], b.State.Units[1]);
        Assert.Contains(Ab.Maneure, t.Abilities);
        int shots = t.Shots, hp = a.TotalHealth;
        var start = t.Pos;
        b.State.Active = a.Id;
        var r = b.Apply(new AttackCmd(a.Id, t.Id) { Side = a.Side });
        Assert.True(r.Ok, r.Error);
        Assert.True(t.Alive);
        Assert.NotEqual(start, t.Pos);
        {
            Assert.True(a.TotalHealth < hp || !a.Alive);
            Assert.True(t.Shots < shots || shots == 0);
        }
    }
}
