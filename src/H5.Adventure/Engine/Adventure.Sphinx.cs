using H5.Adventure.Data;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Numerics;

namespace H5.Adventure.Engine;

/// <summary>
/// Answer the riddle a Sphinx posed (UI/Sphinx: the answer position 0..2 on the Riddle page and the reward
/// picked on the ChooseReward page: 0 gold, 1 artifact, 2 experience — exe 006ebe20).
/// </summary>
public sealed record AnswerSphinxCmd(int HeroId, int Sphinx, int Answer, int Reward) : AdvCommand;

/// <summary>A Sphinx poses a riddle: the question and the three answers in the order shown.</summary>
public sealed record SphinxRiddlePosed(int HeroId, int Object, string Question, string[] Answers) : AdvEvent;

// Sphinx (CAdvMapSphinx, visit 009cb070; screen 006ebfd0 / state handler 006eb640).
public sealed partial class Adventure
{
    /// <summary>
    /// The riddle a Sphinx uses: its own (RandomRiddle false) or the next one drawn from the riddle pool
    /// (CRiddlesPool 00ced780: index clamp(trunc(n·f), 0, n−1) with f = rand[0,100]·0.01, the pick is swapped
    /// with the last entry and dropped; an empty pool is refilled from GameMechanics/SphinxRiddles/RandomGroup).
    /// </summary>
    /// <summary>
    /// r = 008e7840(0, 100) on the sphinx's own seed H(world seed, sphinx +8, 0) (009cb1b1..009cb1d8: world vf 0x124 = +0x50,
    /// 008e7930), the same at every visit; the sphinx's world id (+8) is taken as its map object index.
    /// </summary>
    int PickRiddleRoll(MapObject o) => ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index), 0), 0, 100);

    /// <summary>The pool index for a pool of <paramref name="n"/> and roll <paramref name="r"/> (009cb1e1 → 00ced7b9).</summary>
    public static int RiddleIndex(int n, int r) => Math.Clamp((int)X87.Mul(n, X87.Mul(r, 0.01f)), 0, n - 1);

    SphinxRiddle? DrawRiddle(MapObject o)
    {
        if (!o.SphinxRandomRiddle) return o.SphinxRiddle;
        var group = Db.RandomRiddles;
        if (group.Count == 0) return null;
        if (S.RiddlePool.Count == 0) S.RiddlePool.AddRange(Enumerable.Range(0, group.Count));
        int n = S.RiddlePool.Count;
        // The visit 009cb070 computes f: FILD r (008e7840(0, 100)), FMUL float 0.01 (00e15a80) under the game's _PC_24 /
        // _RC_CHOP, FSTP float (009cb1dd..009cb1f0); the pool then does FILD n, FMUL f (chopped) and a C cast (OR AH,0xc,
        // 00ced7b9..00ced7d5): truncated.
        int i = RiddleIndex(n, PickRiddleRoll(o));
        int pick = S.RiddlePool[i];
        S.RiddlePool[i] = S.RiddlePool[n - 1];
        S.RiddlePool.RemoveAt(n - 1);
        return group[pick];
    }

    /// <summary>
    /// Visit (009cb070): a used Sphinx (or one without a riddle of at least three answers) shows its "refuse"
    /// message (messagesFileRef[3]); otherwise a riddle is drawn and its answers arranged — the right one
    /// (answers[0]) at position rand[0,2], the others drawn in turn from the remaining answers.
    /// </summary>
    void VisitSphinx(HeroState h, MapObject o)
    {
        var os = S.Obj(o.Index);
        PlayerByIndex(h.Owner)?.VisitedObjects.Add(o.Index);
        var riddle = os.SphinxUsed ? null : DrawRiddle(o);
        if (riddle == null || riddle.Answers.Count < 3)
        {
            Emit(new ObjectVisited(h.Id, o.Index, "sphinx:refuse"));
            return;
        }
        // 009cb2ed..009cb3d9: the right answer's slot 008e7840(H(world seed, sphinx +8, 1), 0, 2); slot i's wrong answer
        // 008e7840(H(world seed, sphinx +8, i + 2), 0, left − 1), taken out of the list in order.
        var (order, correct) = SphinxAnswerOrder(o, riddle.Answers.Count);
        os.Riddle = new PendingRiddle
        {
            Hero = h.Id, Question = riddle.Question, Answers = order.Select(a => riddle.Answers[a]).ToArray(), Correct = correct,
            Experience = riddle.Experience, Gold = riddle.Gold, Artifact = riddle.Artifact,
        };
        Emit(new SphinxRiddlePosed(h.Id, o.Index, riddle.Question, os.Riddle.Answers));
    }

    /// <summary>009cb070's answer order: the shown slot of each answer index (0 = the right one) and the right slot.</summary>
    public (int[] Order, int Correct) SphinxAnswerOrder(MapObject o, int answers)
    {
        int correct = ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index), 1), 0, 2);
        var rest = Enumerable.Range(1, answers - 1).ToList();
        var order = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (i == correct) { order[i] = 0; continue; }
            int k = ExeHashRandom.Range(ExeHashRandom.Hash(S.WorldSeed, WorldId(o.Index), i + 2), 0, rest.Count - 1);
            order[i] = rest[k];
            rest.RemoveAt(k);
        }
        return (order, correct);
    }

    string? DoAnswerSphinx(AnswerSphinxCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Sphinx);
        if (o == null || o.Kind != ObjectKind.Sphinx) return "not a sphinx";
        var os = S.Obj(c.Sphinx);
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the sphinx";
        if (os.Riddle is not { } r || r.Hero != h.Id || os.SphinxUsed) return "no riddle posed";
        if (c.Answer is < 0 or > 2 || c.Reward is < 0 or > 2) return "bad choice";
        os.Riddle = null;
        // The used flag +0xd0 has one writer, 009cb000 (IAdvMapGuarded vf 0xc), called only by the combat end 00af6680
        // for the beaten guarded side. The right-answer handler 006ebe20 sends the reward command and closes the screen
        // (vf 0 of screen +0x184, the dialog queue); the Sphinx itself (screen +0x18c) is passed only to CFightSphinxCmd
        // (006ebd20). So a right answer leaves the Sphinx unused: the next visit draws the next riddle from the pool.
        if (c.Answer != r.Correct)
        {
            // Wrong answer (006ebd20 → CFightSphinxCmd 004331c0 → CCombatHeroVsSphinxArenaAndOpponentsLoader, vf0 004364b0
            // → 00854aa0): the hero fights a copy of himself — both sides are filled by 00c56b90 from the same adventure
            // hero (attacker with his player, defender 004dcdb0(world, 0, 1): no player) — and the defender side holds the
            // Sphinx (004db630 → side +0x60). The finish is in ResolveMirrorBattle; the Sphinx is not marked used.
            Emit(new ObjectVisited(h.Id, c.Sphinx, "sphinx:wrong"));
            S.Battle = new PendingBattle
            {
                AttackerHero = h.Id, DefenderObject = c.Sphinx, Where = h.Pos, MirrorOfAttacker = true,
                DefenderArmy = h.Army.Live().Select(s => new Stack(s.Creature, s.Count) { Artifact = s.Artifact }).ToList(),
            };
            Emit(new BattleRequested(h.Id, -1, c.Sphinx, h.Pos, S.Battle.DefenderArmy.Select(s => new H5.Core.Data.ArmySlot(s.Creature, s.Count)).ToList()));
            return null;
        }
        switch (c.Reward)
        {
            case 0: GiveOne(p, Purse.Gold, r.Gold); break;                    // CAddPlayerMoneyCmd
            case 1: if (r.Artifact != null) GiveArtifact(h, r.Artifact, announce: true); break; // CGiveArtefactCmd
            case 2: GainExperience(h, r.Experience); break;                      // CGiveHeroExperienceCmd
        }
        Emit(new ObjectVisited(h.Id, c.Sphinx, "sphinx:rewarded"));
        return null;
    }
}
