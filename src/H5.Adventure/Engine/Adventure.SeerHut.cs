using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Engine;

/// <summary>Hand the quest item over at a Seer Hut the hero stands at (UI/SeerHut "Complete Quest").</summary>
public sealed record CompleteSeerQuestCmd(int HeroId, int Hut) : AdvCommand;

/// <summary>Take on a Seer Hut's quest (UI/SeerHut "Accept" on the first visit, exe 006ef170: only in mode 1).</summary>
public sealed record AcceptSeerQuestCmd(int HeroId, int Hut) : AdvCommand;

// Seer Huts (AdvMapSeerHut <Quest>): objectives with enum-index parameters (types.xml) and an award.
public sealed partial class Adventure
{
    /// <summary>
    /// What the quest asks for, resolved from its parameters: OBTAIN_ARTIFACT [artifact], ASSEMBLE_ARMY
    /// [creature, count], COLLECT_RESOURCES [resource, amount], ADVANCE_HEROES [count, level, hero name],
    /// DEFEAT_NEUTRALS [monster object name]. MANUAL quests are driven by the map script.
    /// </summary>
    public (string Kind, string? Id, int Amount, string? Name) QuestRequirement(SeerQuest q)
    {
        var p = q.Objective.Parameters;
        int P(int i) => i < p.Count && int.TryParse(p[i], out int v) ? v : 0;
        string? Str(int i) => i < p.Count && p[i].Length > 0 ? p[i] : null;
        return q.Objective.Kind switch
        {
            "OBJECTIVE_KIND_OBTAIN_ARTIFACT" => ("artifact", Db.EnumName("ArtifactEffect", P(0)), 1, null),
            "OBJECTIVE_KIND_ASSEMBLE_ARMY" => ArmyShownPair(p) is var (c, n) ? ("army", c != 0 ? Db.EnumName("CreatureType", c) : null, n, null) : ("army", null, 0, null),
            "OBJECTIVE_KIND_COLLECT_RESOURCES" => ("resources", null, 1 < p.Count && int.TryParse(p[1], out int amt) ? amt : 1, P(0).ToString()),   // 00b44ab0: amount default 1
            "OBJECTIVE_KIND_ADVANCE_HEROES" => ("level", null, P(1), Str(2)),
            "OBJECTIVE_KIND_DEFEAT_NEUTRALS" => ("neutrals", null, 1, Str(0)),
            "OBJECTIVE_KIND_MANUAL" => ("manual", null, 0, null),
            // KILL_CREATURES (ctor 00b455a0): parameter 0 the creature (+0x30, 0 when FUN_0089fbf0 finds no such
            // creature), 1 the count (+0x34, default 0).
            "OBJECTIVE_KIND_KILL_CREATURES" => ("kill", P(0) != 0 ? Db.EnumName("CreatureType", P(0)) : null, P(1), null),
            _ => ("unknown", null, 0, null),
        };
    }

    /// <summary>
    /// The (creature, count) pair the quest item shows for ASSEMBLE_ARMY: its info getter 00b43370 takes the first node
    /// of the requirement map (00c44170: the first non-empty bucket's head). The map is an SGI hash_map (ctor 006fa080:
    /// next_prime(10) buckets from the table 00e0c020 — 13, 29, 53, 97, 193, …; 0049d010 finds the key, else 00b8e060
    /// resizes (00b62030: when the element count + 1 exceeds the buckets, to next_prime(count + 1), moving every node,
    /// bucket by bucket from its head, to the head of its new bucket) and puts the new node at its bucket's head; the
    /// bucket is the creature id mod the bucket count). Null when no pair is valid (the box then shows the riddle item).
    /// </summary>
    public static (int Creature, int Count)? ArmyShownPair(IReadOnlyList<string> p)
    {
        int[] primes = { 13, 29, 53, 97, 193, 389, 769, 1543 };
        var buckets = new List<List<(int C, int N)>>();
        for (int i = 0; i < 13; i++) buckets.Add(new());
        int count = 0;
        for (int i = 0; i + 1 < p.Count; i += 2)
        {
            if (!int.TryParse(p[i], out int c) || !int.TryParse(p[i + 1], out int n) || c is < 0 or >= 180 || n < 0) continue;
            var b = buckets[c % buckets.Count];
            int at = b.FindIndex(x => x.C == c);
            if (at >= 0) { b[at] = (c, n); continue; }
            if (count + 1 > buckets.Count && primes.First(x => x >= count + 1) is int np && np > buckets.Count)
            {
                var nb = new List<List<(int C, int N)>>();
                for (int i2 = 0; i2 < np; i2++) nb.Add(new());
                foreach (var old in buckets) foreach (var e in old) nb[e.C % np].Insert(0, e);
                buckets = nb;
            }
            buckets[c % buckets.Count].Insert(0, (c, n));
            count++;
        }
        foreach (var b in buckets) if (b.Count > 0) return b[0];
        return null;
    }

    /// <summary>
    /// ASSEMBLE_ARMY's requirement as its ctor 00b44950 builds it: the parameters in (creature, count) pairs (stride
    /// 0x18 = two strings), each read with sscanf "%i"; a pair counts when the creature is 0 ≤ id &lt; FUN_00acb380() (180)
    /// and the count ≥ 0, map[creature] = count (a later pair of the same creature replaces the earlier one).
    /// </summary>
    public Dictionary<string, int> ArmyRequirement(SeerQuest q)
    {
        var p = q.Objective.Parameters;
        var need = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < p.Count; i += 2)
            if (int.TryParse(p[i], out int c) && int.TryParse(p[i + 1], out int n) && c is >= 0 and < 180 && n >= 0 &&
                Db.EnumName("CreatureType", c) is { } id)
                need[id] = n;
        return need;
    }

    /// <summary>
    /// Whether the quest is met, per the objective conditions of H5_Game.exe (factory 00b45b70 by ObjectiveKind; each
    /// condition's check is vtable +0x10):
    /// <list type="bullet">
    /// <item>COLLECT_RESOURCES (ctor 00b44ab0, check 00b41850): parameter 0 the resource (+0x38, default 0), 1 the
    /// amount (+0x3c, default 1); the player's resources (vf 0xd8) of that index ≥ the amount.</item>
    /// <item>ADVANCE_HEROES (ctor 00b45420, check 00b42690 → 00b425e0): parameter 0 the number of heroes (+0x30, at
    /// least 1; 0 without the parameter), 1 the level (+0x34, 0..40, default 1), 2 a hero name (+0x38); met when that
    /// many of the player's heroes (vf 0xc0; with a name only that hero) have reached the level.</item>
    /// <item>DEFEAT_NEUTRALS (ctor 00b44e40 → 00496160, check 00b41fd0 → 00b41f50): every parameter names a monster;
    /// met when all of them are defeated (an object that is gone counts).</item>
    /// <item>OBTAIN_ARTIFACT (ctor 00b45210, check 00b422c0) and ASSEMBLE_ARMY (ctor 00b44950, check 00b43d30 →
    /// 00b43c60) look at the player's heroes (vf 0xc0), limited to one hero when the caller passes it; which hero the
    /// Seer Hut passes is not traced (TODO(exe)), here the visiting hero. The artifact counts worn (00ca6680) or in the
    /// backpack (00ca6b30); with a location (parameter 1, +0x3c) that names a map region, only while the holder's position —
    /// the town's when he is in one (world vf 0x100 → vf 0xa4), else his own (vf 0x54 → vf 0xc4) — is inside it (region
    /// vf 0xc); a location that names no region is ignored (local_c null: met). The army condition takes
    /// every (creature, count) pair (<see cref="ArmyRequirement"/>) and needs a creature total above their sum.</item>
    /// </list>
    /// What the box reads (004f25f0) is the player's quest objective in state 3 (completed) or 4 (failed): a quest failed
    /// by a ban (<see cref="SeerQuestFailed"/>) counts as fulfilled, and Complete then ends it without the award.
    /// </summary>
    public bool SeerQuestMet(HeroState h, int hut)
    {
        var o = Map.Objects.ElementAtOrDefault(hut);
        var os = S.Obj(hut);
        if (o?.Quest is not { } q || os.QuestDoneBy.Contains(h.Owner)) return false;
        if (os.QuestTakenBy.Contains(h.Owner) && (SeerQuestFailed(h.Owner, hut) || os.QuestMetBy.Contains(h.Owner))) return true;
        return SeerConditionMet(h, hut, q);
    }

    /// <summary>The quest objective's condition check (vtable +0x10, see <see cref="SeerQuestMet"/>) for this hero.</summary>
    bool SeerConditionMet(HeroState h, int hut, SeerQuest q) => SeerConditionMet(h.Owner, h, hut, q);

    /// <summary>
    /// The check for a player with or without a hero: with none (the resources event, check-all) the artifact and army
    /// conditions look at every hero of the player (vf 0xc0) and are met when one of them qualifies.
    /// </summary>
    bool SeerConditionMet(int player, HeroState? hero, int hut, SeerQuest q)
    {
        if (hero == null)
        {
            var (k, _, _, _) = QuestRequirement(q);
            if (k is "artifact" or "army")
                return S.Heroes.Any(x => x.Alive && x.Owner == player && SeerConditionMet(player, x, hut, q));
        }
        var p = PlayerByIndex(player)!;
        var h = hero!;
        var (kind, id, amount, name) = QuestRequirement(q);
        var prm = q.Objective.Parameters;
        int P(int i, int dflt) => i < prm.Count && int.TryParse(prm[i], out int v) ? v : dflt;
        switch (kind)
        {
            case "artifact":
            {
                if (id == null || !(h.Artifacts.Contains(id) || h.Backpack.Contains(id))) return false;
                if (prm.Count < 2 || prm[1].Length == 0 || !Map.Regions.TryGetValue(prm[1], out var region)) return true;
                // 00b422c0: the hero's map object's position (world vf 0x100 → vf 0xa4) — a visiting hero stands on its
                // tile; a hero off the map (garrisoned) takes its town's (hero vf 0x54 → vf 0xc4).
                var at = h.Garrisoned && h.InTown != -1 && Map.Objects.ElementAtOrDefault(h.InTown) is { } town ? town.Pos : h.Pos;
                return region.Contains(at);
            }
            case "army":
            {
                // 00b43c60: every required creature present in at least its count (00b43940 / 00b42cb0) and the hero's
                // creature total (0045a360) greater than the summed requirement (00b42dd0): a hero never hands over his
                // whole army.
                var need = ArmyRequirement(q);
                return need.All(kv => h.Army.Live().Where(st => st.Creature == kv.Key).Sum(st => st.Count) >= kv.Value) &&
                       h.Army.Live().Sum(st => st.Count) > need.Values.Sum();
            }
            case "resources":
            {
                int r = P(0, 0);
                return r is >= 0 and < 7 && p.Purse[r] >= P(1, 1);
            }
            case "level":
            {
                int need = prm.Count > 0 ? Math.Max(1, P(0, 0)) : 0;
                int level = prm.Count > 1 ? Math.Clamp(P(1, 0), 0, 40) : 1;
                int have = S.Heroes.Count(x => x.Alive && x.Owner == player && (name == null || x.DefId == name || x.Name == name) && x.Level >= level);
                return have >= need;
            }
            case "neutrals":
                return prm.Where(n => n.Length > 0).All(n =>
                    Map.Objects.Where(m => m.Kind == ObjectKind.Monster && m.Name == n).All(m => S.Obj(m.Index).Removed));
            case "kill":
                // 00b42840: creature set and KilledCount − baseline (+0x38) ≥ the count.
                return id != null && KilledCount(player, id) - S.Obj(hut).QuestKillBaseline.GetValueOrDefault(player) >= amount;
            default: return false;
        }
    }

    /// <summary>
    /// FUN_00b412f0(player, creature): over the player's heroes (vf 0xc0) the hero kill counter (vf 0x60 = hero +0x1e0,
    /// get 00a84480) of exactly that creature, summed.
    /// </summary>
    int KilledCount(int player, string creature) =>
        S.Heroes.Where(x => x.Alive && x.Owner == player).Sum(x => x.Kills.GetValueOrDefault(creature));

    /// <summary>
    /// Visit (exe 005a5d90 case 0x1d, CSeerHutDialogLogEntry → 006f0ee0): quest state 1 (not taken) opens the box in
    /// mode 1 ("seerhut:offer": Accept takes the quest); state 2 (taken) opens it in mode 2 + fulfilled
    /// ("seerhut": Complete Quest + Cancel when fulfilled, else Accept closes); any other state opens no box.
    /// </summary>
    /// <summary>Reward resource the Seer Hut box shows (exe 006eefe0): the first positive of wood, ore, mercury, crystal, gems, gold — sulfur is skipped.</summary>
    public static int ShownRewardResource(int[] res)
    {
        foreach (int r in new[] { 0, 1, 2, 3, 5, 6 }) if (res[r] > 0) return r;
        return -1;
    }

    void VisitSeerHut(HeroState h, MapObject o)
    {
        var os = S.Obj(o.Index);
        if (o.Quest == null) { Emit(new ObjectVisited(h.Id, o.Index, o.Shared.Type)); return; }
        PlayerByIndex(h.Owner)?.VisitedObjects.Add(o.Index);
        Emit(new ObjectVisited(h.Id, o.Index, os.QuestDoneBy.Contains(h.Owner) ? "seerhut:done" : os.QuestTakenBy.Contains(h.Owner) ? "seerhut" : "seerhut:offer"));
    }

    /// <summary>
    /// The player's taken quest failed: the bannable condition (00afb060) answers "decided, not met" when the common
    /// objective's recorded player (+0x16c, 00afb170) is another player — at the take (004f2560 checks with flags 3) or when
    /// the listener 00afb410 re-checks the players still active (flags 1). State 4 is final.
    /// </summary>
    public bool SeerQuestFailed(int player, int hut) => S.Obj(hut).QuestFailedBy.Contains(player);

    /// <summary>
    /// Whether the visit opens the hut's alternate window (005a5d90 case 0x1d: hut vf 0x1c = 004f2660, the player's hidden
    /// quest objective's state (+0x14, objective vf 0x54), is 4 → 006f0ee0 with param 6 set → 006f0d20 / 006ef3f0) instead of
    /// the quest screen: a quest failed by a ban. The window is the common message box (00676290(2), Box0p) and its only
    /// result (vf 0x3c = 006ef1b0, which the box's confirm 00675e60 calls) is the hut callback of the box mode: mode 1
    /// accept (callback vf 0), modes 2 / 3 Complete (vf 4) — for a failed quest the hand-in that ends it without the award.
    /// </summary>
    public bool SeerHutAlternateBox(int player, int hut) => SeerQuestFailed(player, hut) && !S.Obj(hut).QuestDoneBy.Contains(player);

    /// <summary>
    /// The common objective's state listener (00afb410) for a player's quest objective entering state 2 (taken) with
    /// AllowMultipleActivations off, or state 3 (completed) with AllowMultipleCompletions off: the player is recorded (+0x16c)
    /// and every other player whose objective is still active (state 2) is checked again (vf 0x60(…, 1, 0) → 00c603f0),
    /// which the ban fails (state 4, no award).
    /// "Still active": taken, not met (<see cref="ObjState.QuestMetBy"/> = state 3 is spared), not failed, not handed in.
    /// </summary>
    void SeerQuestStateChanged(int hut, int player, bool completed)
    {
        var o = Map.Objects[hut];
        var os = S.Obj(hut);
        if (completed ? o.Quest!.AllowMultipleCompletions : o.Quest!.AllowMultipleActivations) return;
        os.QuestBanPlayer = player;
        foreach (int other in os.QuestTakenBy)
            if (other != player && !os.QuestDoneBy.Contains(other) && !os.QuestMetBy.Contains(other)) os.QuestFailedBy.Add(other);
    }

    /// <summary>
    /// A check of the player's hidden quest objective (00c60520): in state 2 (taken, neither completed nor failed) the
    /// condition is checked (00c603f0) and, met, the objective enters state 3 (<see cref="ObjState.QuestMetBy"/>), which the
    /// state listener sees (AllowMultipleCompletions off: the ban); nothing is paid there (004f22e0 moved the effect to the
    /// offer). State 3 is final unless the objective can uncomplete (+0x78: the quest's CanUncomplete, forced for kinds 2 / 8
    /// / 0x12, none of which a hut quest uses): then a check carrying flag 2 re-checks it (00c60480) and a condition no
    /// longer met (the conditions answer "decided" only when met, e.g. 00b422c0) returns it to state 2.
    /// The exe checks at the take (004f2560, flags 3, the taking hero) and on the IObjectivesChecker events (vtable
    /// 00e7a474; flags 1 complete, 2 uncomplete): the resources event (slot 1, every purse change) is modelled by
    /// <see cref="PurseChanged"/>, the hero events (army, artifacts, level, kills) by <see cref="HeroQuestEventsEnd"/>.
    /// DEFEAT_NEUTRALS' event (slot 15, all players) is <see cref="ObjEventNeutralsDefeated"/> (a map monster beaten or
    /// joined); a hero joining a player checks kinds 6 / 14 / 16 (slot 2, <see cref="ObjEventHeroJoined"/>).
    /// </summary>
    void SeerQuestCheck(HeroState h, int hut) => SeerQuestCheck(h.Owner, h, hut);

    void SeerQuestCheck(int pl, HeroState? h, int hut, int flags = 3)
    {
        var os = S.Obj(hut);
        if (Map.Objects.ElementAtOrDefault(hut)?.Quest is not { } q) return;
        if (!os.QuestTakenBy.Contains(pl) || os.QuestDoneBy.Contains(pl) || os.QuestFailedBy.Contains(pl)) return;
        if (os.QuestMetBy.Contains(pl))
        {
            if ((flags & 2) != 0 && q.CanUncomplete && !SeerConditionMet(pl, h, hut, q)) os.QuestMetBy.Remove(pl);
            return;
        }
        if ((flags & 1) == 0 || !SeerConditionMet(pl, h, hut, q)) return;
        os.QuestMetBy.Add(pl);
        SeerQuestStateChanged(hut, pl, completed: true);
    }

    /// <summary>
    /// The purse changed (player vf 0xdc = 004fc3e0, vf 0xe0 = 004fc530, vf 0xe4 = 004fc490 all end with the player's
    /// IObjectivesChecker, +0x144 (set by vf 0xa8 = 004fdcf0), vf 4 = slot 1 00afdaf0 → system vf 0(world, player, kind 7,
    /// flags 3, no hero)): every COLLECT_RESOURCES quest the player has taken is checked at once, completing (state 3) when
    /// the purse holds the amount and, with CanUncomplete, returning to active when it no longer does.
    /// </summary>
    void PurseChanged(PlayerState p)
    {
        _questHuts ??= Map.Objects.Where(o => o.Quest != null).Select(o => o.Index).ToArray();
        foreach (int hut in _questHuts)
            if (Map.Objects[hut].Quest!.Objective.Kind == "OBJECTIVE_KIND_COLLECT_RESOURCES") SeerQuestCheck(p.Index, null, hut);
        ObjEventResources(p.Index);   // the same slot checks the map's COLLECT_RESOURCES objectives
    }

    int[]? _questHuts;

    string? DoAcceptSeerQuest(AcceptSeerQuestCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Hut);
        if (o?.Quest == null) return "not a seer hut";
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the seer hut";
        var os = S.Obj(c.Hut);
        if (os.QuestDoneBy.Contains(p.Index) || !os.QuestTakenBy.Add(p.Index)) return "quest already taken";
        // 004f2560: the offer and the quest objectives enter state 2 (the listener 00afb410 runs), then the quest is checked
        // (vf 0x60 flags 3): a ban by another recorded player fails it at once.
        SeerQuestStateChanged(c.Hut, p.Index, completed: false);
        if (os.QuestBanPlayer >= 0 && os.QuestBanPlayer != p.Index) os.QuestFailedBy.Add(p.Index);
        // The KILL_CREATURES baseline (condition vf 8 = 00b427f0): the objective's state setter 00c5fec0 calls the condition's
        // vf 8(world, player) when the objective enters state 2, which the take (004f2560, vf 0x58(…, 2, 0)) does.
        if (QuestRequirement(o.Quest) is ("kill", { } cr, _, _)) os.QuestKillBaseline[p.Index] = KilledCount(p.Index, cr);
        // 004f2560 then checks the quest objective with the taking hero (vf 0x60(world, player, 3, hero)).
        SeerQuestCheck(h, c.Hut);
        return null;
    }

    string? DoCompleteSeerQuest(CompleteSeerQuestCmd c)
    {
        var p = Current;
        var h = S.Hero(c.HeroId);
        var o = Map.Objects.ElementAtOrDefault(c.Hut);
        if (o?.Quest is not { } q) return "not a seer hut";
        if (h == null || !h.Alive || h.Owner != p.Index || !HeroAt(h, o)) return "hero must visit the seer hut";
        if (!S.Obj(c.Hut).QuestTakenBy.Contains(p.Index)) return "quest not taken";
        var os = S.Obj(c.Hut);
        if (os.QuestDoneBy.Contains(p.Index)) return "quest already completed";
        // The hand-in itself checks nothing (DEFEAT_NEUTRALS: checker slot 15, ObjEventNeutralsDefeated).
        // 004f25f0 / 004f26b0 read the quest objective's state, completed (3) or failed (4), without a re-check: a quest once
        // met pays even when the condition no longer holds (its contribution then takes what is there).
        if (!os.QuestFailedBy.Contains(p.Index) && !os.QuestMetBy.Contains(p.Index)) return "quest not fulfilled";
        // 004f26b0: the offer objective takes the quest objective's state; a failed quest (4) ends with no award.
        if (os.QuestFailedBy.Contains(p.Index))
        {
            os.QuestDoneBy.Add(p.Index);
            Emit(new ObjectVisited(h.Id, c.Hut, "seerhut:failed"));
            return null;
        }
        // The contribution is always taken: the hut's ctor 004f2b50 builds both of its objectives from a copy of the quest
        // with TakeContribution forced on (004f2d90: copy +0x52 = 1, the field 00a32820 fills from SObjective +0x100), and
        // the objective ctor 00c60eb0 then composes the condition's contribution effect (condition vf 0x18 = 00b47450,
        // this + 0x30) with the award (FUN_00a7ea50). The map's own TakeContribution is never read for a hut.
        // OBTAIN_ARTIFACT's effect 00b424b0 removes the artifact worn (00ca6710) or else from the backpack (00ca6c40).
        // The award and the contribution are paid once, here, to the hand-in hero: the hut's Initialize (IInitializableObject
        // slot 0 = 004f22e0, run when the hut is added to the world, 0041aad0 → 0041aa40) moves, for each player, the hidden
        // quest objective's composed effect (CObjective vf 0x80 = 00c61b80, +0xa8) onto the offer objective (vf 0x84 =
        // 00c5fd00) and sets the quest objective's to null, so its completion (00c603f0 → 00c5fc90, null-checked) pays
        // nothing; the hand-in (004f26b0 → offer vf 0x58 = 00c60350, state 3) applies it with the hand-in hero. The composed
        // effect (00a7e950, apply 00a7e290) runs the contribution first (+0x24), then the award (+0x28). A contribution that
        // is no longer there takes nothing: 00b424b0 returns when the artifact is neither worn nor in the backpack;
        // COLLECT_RESOURCES' 00b418e0 subtracts the amount from a copy of the purse and sets it (player vf 0xdc = 004fc3e0,
        // negatives clamped to 0 by 009d0770).
        {
            var (kind, id, _, _) = QuestRequirement(q);
            switch (kind)
            {
                case "artifact" when id != null:
                    if (h.Artifacts.Remove(id)) TakeInstance(h, id, true);
                    else if (BagRemove(h, id)) TakeInstance(h, id, false);
                    break;
                case "army":
                    // ASSEMBLE_ARMY's effect 00b42e40: for each (creature, count) of the requirement map, the hero's army
                    // (hero vf 0x48, a getter: the pushed (creature, −1) are 0045a440's own arguments) loses that many
                    // (0045a440(army, creature, count, slot −1)): the slots from the last to the first; a stack larger than
                    // what is left is cut down (004ba8f0); a stack that would go whole is removed only when the army allows
                    // it (army vf 0x18 = 00c66e90), else it keeps one creature; the walk stops once the count is taken.
                    foreach (var (cr, n) in ArmyRequirement(q))
                    {
                        int left = n;
                        for (int i = h.Army.Length - 1; i >= 0 && left > 0; i--)
                        {
                            if (h.Army[i] is not { } st || st.Creature != cr) continue;
                            if (left < st.Count) { st.Count -= left; left = 0; continue; }
                            int take = st.Count;
                            if (!(h.Army.StackCount() > 1)) take = st.Count - 1;   // army vf 0x18, as the Slave Market's
                            if (take < st.Count) st.Count -= take;
                            else h.Army[i] = null;
                            left -= take;
                        }
                    }
                    Emit(new ArmyChanged(h.Id, -1));
                    break;
                case "resources":
                {
                    // The condition's resource (+0x38 = effect +8, default 0) and amount (+0x3c = effect +0xc, default 1).
                    var prm = q.Objective.Parameters;
                    int r = prm.Count > 0 && int.TryParse(prm[0], out int v0) ? v0 : 0;
                    int n = prm.Count > 1 && int.TryParse(prm[1], out int v1) ? v1 : 1;
                    if (r is >= 0 and < 7) GiveOne(p, r, -Math.Min(n, Math.Max(0, p.Purse[r])));
                    break;
                }
            }
        }
        os.QuestDoneBy.Add(p.Index);
        GiveSeerAward(h, p, q);
        Emit(new ObjectVisited(h.Id, c.Hut, "seerhut:complete"));
        return null;
    }

    /// <summary>
    /// The award (CObjectiveAwardEffect apply 00a7e2c0, switch on the award type +0x28): 1 experience through the hero's
    /// modifiers (vf 0x19c → vf 0x198); 2 resources to the player (+0x30, vf 0xd8 / 0xdc); 3 attribute (vf 0x1bc(+0x50,
    /// +0x54)); 4 artifact (+0x58, vf 0x80 / 0x84, TT_ARTIFACT_FOUND); 5 spell (+0x5c, vf 0xe8(spell, 0)); 6 creatures
    /// (+0x64 × +0x68 into the army, vf 0x378); 10 skill (+0x80) raised one level at a time from the hero's mastery
    /// (vf 0x174) up to +0x7c (vf 0x1cc / 0x1c8, NEW_SKILL / NEW_ABILITY). AWARD_SPELL_POINTS, AWARD_MORALE and
    /// AWARD_LUCK (7, 8, 9) have no case: nothing is given (the box shows them as UNKNOWN_FORMAT too, 006efb10).
    /// TODO(exe): vf 0x1cc (the per-level refusal) and the hero vf 0x80 artifact test are not decoded; MASTERY_EXTRA_EXPERT
    /// is capped at Expert here.
    /// </summary>
    void GiveSeerAward(HeroState h, PlayerState p, SeerQuest q) => GiveAward(h, p, q);

    /// <summary>
    /// 00a7e2c0 with its hero argument: AWARD_RESOURCE (2) goes to the player first, whatever the hero; every other type
    /// needs a hero (a null one gives nothing), as a map objective's award from a check with no hero or from a script.
    /// </summary>
    void GiveAward(HeroState? h, PlayerState p, ObjectiveAward q)
    {
        if (q.AwardType == "AWARD_RESOURCE")
        {
            for (int i = 0; i < 7; i++) if (q.Resources[i] != 0) GiveOne(p, i, q.Resources[i]);
            return;
        }
        if (h == null) return;
        switch (q.AwardType)
        {
            case "AWARD_EXPERIENCE": GainExperience(h, q.Experience); break;
            case "AWARD_ATTRIBUTE":
                AddStat(h, q.Attribute switch
                {
                    "HERO_ATTRIB_ATTACK" => "Attack", "HERO_ATTRIB_DEFENCE" => "Defence",
                    "HERO_ATTRIB_SPELLPOWER" => "SpellPower", _ => "Knowledge",
                }, q.AttributeAmount);
                break;
            // 00a7e498: the owner's announcement (kind 2) with RPGRoot TT_ARTIFACT_FOUND as its text.
            case "AWARD_ARTIFACT" when q.Artifact != null: GiveArtifact(h, q.Artifact, announce: true, found: true); break;
            case "AWARD_SPELL" when q.Spell != null:
                LearnSpell(h, q.Spell, force: true);
                Emit(new SpellAwarded(h.Id, q.Spell));   // 00a7e536: posted after the learn, whatever it did
                break;
            case "AWARD_CREATURE" when q.Creature != null:
                if (h.Army.TryAdd(q.Creature, q.CreatureCount)) Emit(new ArmyChanged(h.Id, -1));
                break;
            case "AWARD_SKILL" when q.Skill != null:
            {
                // 00a7e2c0 case 10: steps = max(0, award mastery (+0x7c) − current (vf 0x174)); each step stops when
                // vf 0x1cc = 00b4f760 refuses: 1 a perk id (record +0x48), 2 a new skill with no free slot (vf 0x1b8 =
                // 00b4d380: 5 − the skills that are neither +0x48 nor +0x4c), 3 already Expert (> 2), so
                // MASTERY_EXTRA_EXPERT ends at Expert; else vf 0x1c8 raises one level. The record is the Skills.xdb row
                // (table 00fe72dc, reader 008492b0): +0x48 SkillType (0 = SKILLTYPE_SKILL), +0x4c HeroClass — so a class
                // (racial) skill takes no slot.
                int target = q.Mastery switch { "MASTERY_EXTRA_EXPERT" => 4, "MASTERY_EXPERT" => 3, "MASTERY_ADVANCED" => 2, "MASTERY_BASIC" => 1, _ => 0 };
                bool perk = Db.Perks.TryGetValue(q.Skill, out var sd) && !sd.IsSkill;
                for (int step = Math.Max(0, target - (int)h.MasteryOf(q.Skill)); step > 0 && !perk; step--)
                {
                    var cur = h.MasteryOf(q.Skill);
                    if (cur > Mastery.Advanced || (cur == Mastery.None && FreeSkillSlots(h) < 1)) break;
                    LearnSkillLevel(h, q.Skill, announceKind: 3);   // 00a7e776: each step's NEW_SKILL / NEW_ABILITY, kind 3
                }
                break;
            }
        }
    }

    /// <summary>
    /// 00b4d380 (hero vf 0x1b8): 5 − the hero's skill entries whose Skills.xdb row has neither a SkillType (+0x48, a perk)
    /// nor a HeroClass (+0x4c, a class skill).
    /// </summary>
    int FreeSkillSlots(HeroState h) => 5 - h.Skills.Count(s => s.Mastery > Mastery.None
        && !(Db.Perks.TryGetValue(s.SkillId, out var d) && (!d.IsSkill || d.HeroClass is { Length: > 0 } and not "HERO_CLASS_NONE")));
}
