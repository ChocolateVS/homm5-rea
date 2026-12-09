using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// The hero events of the objectives checker (IObjectivesChecker, vtable 00e7a474), which check a player's quest
/// objectives of one kind with the hero the event is about. Each hero keeps the checker at hero +0x1ac (IHero +0x190;
/// serialized by 00b5b5c6 → 00454b40, the CPtr&lt;IObjectivesChecker&gt; field 0x17), and its own code calls it:
/// <list type="bullet">
/// <item>army: the hero army interface (hero +0x24, vtable 00e7e460) vf 0xc = 00b56fc0 (creatures added) → slot 4
/// (kind 6, flags 1) and vf 0x10 = 00b57270 (a slot set) → slot 5 (kind 6, flags 3); hero vf 0x2e8 = 00b4d720 → slot 5,
/// called by CSplitStackCmd (00432160), CJoinCreaturesCmd (00431e50), CEnterWhirlpoolCmd (0042e0f0) and the building
/// visit 00b00e30;</item>
/// <item>artifacts: an artifact added (00b52790 → 00b4d940, and 00b575af) → slot 7 (kind 14, flags 1); removed (hero
/// vf 0x90 = 00b543d0) → slot 8 (kind 14, flags 2); hero vf 0x2fc = 00b4d760 → slot 9 (kind 14, flags 3), called by
/// CAdvMapHero 008e2e80;</item>
/// <item>level: the level-up (hero vf 0x1d0 = 00b575d0) → slot 10 (kind 16, flags 1);</item>
/// <item>kills: the kill counter interface (hero +0x2c, vtable 00e7e458, vf 0 = 00b4d7a0) → slot 17 (kind 17, flags 1).</item>
/// </list>
/// Ours compares each hero's army, artifacts, level and kill counts before and after a command (and between
/// commands, for what scripts changed) and runs the same checks for the heroes that changed.
/// </summary>
public sealed partial class Adventure
{
    readonly record struct HeroQuestSig(string Army, string Worn, string Bag, int Level, int Kills, Dictionary<string, int> Arts);

    Dictionary<int, HeroQuestSig>? _questSigs;

    /// <summary>Any hut quest of a hero-event kind taken and still open (else nothing is tracked).</summary>
    bool HeroQuestEventsActive()
    {
        _questHuts ??= Map.Objects.Where(o => o.Quest != null).Select(o => o.Index).ToArray();
        foreach (int hut in _questHuts)
        {
            if (QuestRequirement(Map.Objects[hut].Quest!).Kind is not ("army" or "artifact" or "level" or "kill")) continue;
            var os = S.Obj(hut);
            foreach (int p in os.QuestTakenBy)
                if (!os.QuestDoneBy.Contains(p) && !os.QuestFailedBy.Contains(p)) return true;
        }
        return false;
    }

    static HeroQuestSig QuestSig(HeroState h)
    {
        var arts = new Dictionary<string, int>();
        foreach (var a in h.Artifacts.Concat(h.Backpack)) arts[a] = arts.GetValueOrDefault(a) + 1;
        return new HeroQuestSig(
            string.Join(";", h.Army.Select(s => s is { Count: > 0 } ? s.Creature + "*" + s.Count : "")),
            string.Join(";", h.Artifacts.OrderBy(a => a, StringComparer.Ordinal)),
            string.Join(";", h.Backpack.OrderBy(a => a, StringComparer.Ordinal)),
            h.Level, h.Kills.Values.Sum(), arts);
    }

    Dictionary<int, HeroQuestSig> QuestSigs() =>
        S.Heroes.Where(h => h.Alive && h.Owner >= 0).ToDictionary(h => h.Id, QuestSig);

    /// <summary>Called at the start of a command: the changes since the last command (scripts) are events too.</summary>
    void HeroQuestEventsBegin()
    {
        if (!HeroQuestEventsActive() & !ObjHeroEventsActive()) { _questSigs = null; return; }
        if (_questSigs != null) HeroQuestEvents(_questSigs);
        _questSigs = QuestSigs();
    }

    /// <summary>Called after a command: runs the checks of the heroes it changed.</summary>
    void HeroQuestEventsEnd()
    {
        if (_questSigs != null) HeroQuestEvents(_questSigs);
        _questSigs = HeroQuestEventsActive() | ObjHeroEventsActive() ? QuestSigs() : null;
    }

    void HeroQuestEvents(Dictionary<int, HeroQuestSig> before)
    {
        foreach (var h in S.Heroes.ToList())
        {
            if (!h.Alive || h.Owner < 0 || !before.TryGetValue(h.Id, out var a)) continue;
            var b = QuestSig(h);
            if (a.Army != b.Army) HeroQuestEvent(h, "army", 3);
            if (a.Worn != b.Worn || a.Bag != b.Bag)
            {
                bool gained = b.Arts.Any(kv => kv.Value > a.Arts.GetValueOrDefault(kv.Key));
                bool lost = a.Arts.Any(kv => kv.Value > b.Arts.GetValueOrDefault(kv.Key));
                bool moved = !gained && !lost;   // worn <-> backpack: the exe removes, then adds
                if (lost || moved) HeroQuestEvent(h, "artifact", 2);
                if (gained || moved) HeroQuestEvent(h, "artifact", 1);
            }
            if (b.Level > a.Level) HeroQuestEvent(h, "level", 1);
            if (b.Kills > a.Kills) HeroQuestEvent(h, "kill", 1);
        }
    }

    /// <summary>System vf 0 (00afe9a0) for the hero's player: every quest objective of the kind, checked with the hero.</summary>
    void HeroQuestEvent(HeroState h, string kind, int flags)
    {
        foreach (int hut in _questHuts!)
            if (QuestRequirement(Map.Objects[hut].Quest!).Kind == kind) SeerQuestCheck(h.Owner, h, hut, flags);
        // The same checker slots check the map's objectives of the kind (Adventure.Objectives).
        ObjHeroEvent(h, kind switch { "army" => KindAssembleArmy, "artifact" => KindObtainArtifact, "level" => KindAdvanceHeroes, _ => KindKillCreatures }, flags);
    }
}
