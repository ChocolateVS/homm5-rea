using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

// What a player's adventure-map tooltip may reveal about a wandering monster (exe tooltip producer 004efc30,
// IAdvMapMonster slot +0x28, filling NWorld::SAdvMapMonsterTooltip for the window builder 005fc420).
public sealed partial class Adventure
{
    /// <summary>
    /// CHero vcall 0x230 (00b4bfd0): 12; Scouting (skill 0x14) → 12 + HeroSkills Scouting_VisibilityIncrease
    /// (stats +0x118); Disguise and Reckon (0x70) adds DisguiseAndReckon_VisibilityIncrease (+0x11c); a Crown of Many
    /// Eyes (artifact 12; 00ca6680 counts them, any count) +4; never below 0. The monster tooltip measures its reach with
    /// it (004fcf90), and it is the hero's sight (<see cref="LookRange"/>).
    /// </summary>
    public int ReckonRadius(HeroState h)
    {
        var skills = Db.Stats.Root.Element("adventure")?.Element("HeroSkills");
        int r = 12;
        if (h.HasPerk("HERO_SKILL_SCOUTING")) r = skills.Int("Scouting_VisibilityIncrease", 0) + 12;
        if (h.HasPerk("HERO_SKILL_DISGUISE_AND_RECKON")) r += skills.Int("DisguiseAndReckon_VisibilityIncrease", 0);
        if (h.Artifacts.Contains("CROWN_OF_MANY_EYES")) r += 4;
        return Math.Max(0, r);
    }

    /// <summary>
    /// 004fcf90: every live hero of <paramref name="player"/> that has Scouting or Disguise and Reckon and stands on the
    /// monster's floor within <see cref="ReckonRadius"/> (dx² + dy² ≤ r²) lets the tooltip show exact counts
    /// (Scouting) and the monster's courage (Disguise and Reckon).
    /// </summary>
    public (bool ExactCounts, bool Courage) MonsterInsight(int player, Tile monster)
    {
        bool exact = false, courage = false;
        foreach (var h in S.Heroes.Where(h => h.Alive && h.Owner == player && h.Owner >= 0))
        {
            bool scouting = h.HasPerk("HERO_SKILL_SCOUTING"), reckon = h.HasPerk("HERO_SKILL_DISGUISE_AND_RECKON");
            if (!scouting && !reckon || h.Pos.Floor != monster.Floor) continue;
            long dx = monster.X - h.Pos.X, dy = monster.Y - h.Pos.Y, r = ReckonRadius(h);
            if (dx * dx + dy * dy > r * r) continue;
            exact |= scouting;
            courage |= reckon;
        }
        return (exact, courage);
    }

    /// <summary>004e9ac0: ARMY_DANGER_* index of the monsters' share of the total strength (0.2 / 0.4 / 0.6 / 0.8).</summary>
    public static int DangerLevel(double monsterShare)
    {
        float v = (float)monsterShare;
        return v < 0.2f ? 0 : v < 0.4f ? 1 : v < 0.6f ? 2 : v < 0.8f ? 3 : 4;
    }

    /// <summary>
    /// 004ea7a0: the threat level of <paramref name="guards"/> for <paramref name="hero"/> — monster strength M (no hero)
    /// and hero strength H (its army with the hero, 004ea5c0), level of M / (H + M); null without a hero or live
    /// monsters (004ea750). 004ea5c0 is the AI's army sum (<see cref="AI.OriginalAdventureAI.AiArmyPower"/>, mode 0):
    /// per stack max(Power, 1) · the hero's level factor (world vf 0x120 → the difficulty row, 00c02a90) · count, × the
    /// difficulty's CowardiceVersusHuman + 1 when the hero's player is human (player vf 0x184, 00c02ac0); both sums go to
    /// floats (FILD / FSTP) and the share is a float division (004ea7f4..004ea80c).
    /// </summary>
    public int? MonsterDanger(HeroState? hero, IEnumerable<Stack> guards)
    {
        var live = guards.Where(g => g is { Count: > 0 } && !string.IsNullOrEmpty(g.Creature)).ToList();
        if (hero == null || !hero.Alive || live.Count == 0) return null;
        return DangerShare(AiSum(live, null), AiSum(hero.Army.Live(), hero));
    }

    long AiSum(IEnumerable<Stack> army, HeroState? hero) =>
        AI.OriginalAdventureAI.AiArmyPower(this, AiStats, AiStats.Difficulty[Math.Clamp(S.Difficulty, 0, 3)], army, hero);

    /// <summary>004e9ac0 of t / (h + t), each sum a float, the sum and the quotient chopped to 24 bits.</summary>
    static int DangerShare(long t, long h) => DangerLevel(H5.Core.Numerics.X87.Div((float)t, H5.Core.Numerics.X87.Add((float)h, (float)t)));

    /// <summary>00a85030: both players exist and have the same team (player vf 0x14).</summary>
    public bool SameTeam(int a, int b) =>
        S.Players.Find(p => p.Index == a) is { } pa && S.Players.Find(p => p.Index == b) is { } pb && pa.Team == pb.Team;

    /// <summary>
    /// 004ea880: the threat level of <paramref name="target"/>'s army with the hero for <paramref name="selected"/> — target
    /// strength T and selected strength H (each army with its hero, 004ea5c0 as in <see cref="MonsterDanger"/>), level of T / (H + T); null without a
    /// selected hero or when the target's army has no live stack (004ea750).
    /// </summary>
    public int? HeroDanger(HeroState? selected, HeroState target)
    {
        if (selected == null || !selected.Alive || !target.Army.Live().Any()) return null;
        return DangerShare(AiSum(target.Army.Live(), target), AiSum(selected.Army.Live(), selected));
    }

    /// <summary>
    /// 004bbeb0: the stack a disguised army shows — the highest CreatureTier (creature +0x8c); on a tie an upgraded
    /// creature (+0x100 BaseCreature set) replaces a non-upgraded one, otherwise the first one stays.
    /// </summary>
    public string? DisguiseCreature(IEnumerable<Stack?> army)
    {
        CreatureDef? best = null;
        string? id = null;
        foreach (var s in army)
        {
            if (s is not { Count: > 0 }) continue;
            var c = Core.Creatures.GetValueOrDefault(s.Creature);
            if (best == null || c == null) { if (best == null) { best = c; id = s.Creature; } continue; }
            bool Upg(CreatureDef d) => d.BaseCreature is { Length: > 0 } b && b != "CREATURE_UNKNOWN";
            if (best.Tier < c.Tier || best.Tier == c.Tier && !Upg(best) && Upg(c)) { best = c; id = s.Creature; }
        }
        return id;
    }

    /// <summary>
    /// What the adventure-map hero tooltip (SAdvMapHeroTooltip, filled by 00b584f0 for the viewing player) shows:
    /// an ally (same team, 00a85030) sees the level, the attributes and exact counts (army mode 0); for anyone else the
    /// counts are exact when the hero is the viewer's own or a Scouting hero of the viewer reaches it (00b4c130 →
    /// 004fcf90 second flag), rough otherwise (mode 1); a hero with Disguise and Reckon (skill 0x70) shows rough counts
    /// to a Scouting viewer and otherwise every stack as its <see cref="DisguiseCreature"/> with unknown counts (mode 3).
    /// The threat level (004ea880) is set for a non-ally hero against the viewer's selected hero, not in mode 3.
    /// A viewer of kind 2 (player vf 0x44 == 2: in ghost mode, <paramref name="ghostViewer"/>) sees a non-ally hero in
    /// mode 3 and gets no threat level (00b584f0: bVar9 set, the exact flag cleared; the threat only when vf 0x44 ≠ 2).
    /// </summary>
    public (bool Ally, ArmyDetail Detail, int? Danger) HeroTooltipFacts(int viewer, HeroState h, HeroState? selected, bool ghostViewer = false)
    {
        if (h.Owner >= 0 && SameTeam(viewer, h.Owner)) return (true, ArmyDetail.Exact, null);
        if (ghostViewer) return (false, ArmyDetail.Disguised, null);
        bool exact = h.Owner == viewer || MonsterInsight(viewer, h.Pos).ExactCounts;
        if (h.HasPerk("HERO_SKILL_DISGUISE_AND_RECKON") && !exact) return (false, ArmyDetail.Disguised, null);
        var detail = exact && !h.HasPerk("HERO_SKILL_DISGUISE_AND_RECKON") ? ArmyDetail.Exact : ArmyDetail.Rough;
        return (false, detail, HeroDanger(selected, h));
    }

    /// <summary>
    /// What the adventure-map town tooltip (SAdvMapTownTooltip, filled by 00cd57f0 for the viewing player) shows: the town
    /// level (town vf 0x78 = <see cref="TownState.DevLevel"/>) and the gold income (the town income's 7th resource) only
    /// when known — an ally's town or one a Scouting hero of the viewer reaches (004fcf90 second flag); the army is the
    /// garrison hero's when one stands there, else the garrison, exact when known, rough otherwise (00b496d0 mode 0 / 1);
    /// the threat level of a non-ally town for the selected hero: 004ea880 against the garrison hero, else 004ea7a0
    /// against the garrison (<see cref="MonsterDanger"/>). A viewer of kind 2 (ghost mode) gets no threat level (00cd57f0 computes
    /// it only when vf 0x44 ≠ 2); the army mode stays 0 / 1 (no mode 3 for towns).
    /// </summary>
    public (bool Known, ArmyDetail Detail, Stack?[] Army, HeroState? GarrisonHero, int? Danger) TownTooltipFacts(int viewer, TownState t, HeroState? selected, bool ghostViewer = false)
    {
        bool ally = t.Owner >= 0 && SameTeam(viewer, t.Owner);
        bool known = ally || MonsterInsight(viewer, t.Pos).ExactCounts;
        var gh = S.Heroes.FirstOrDefault(h => h.Alive && h.Garrisoned && h.InTown == t.Object);
        int? danger = null;
        if (!ally && !ghostViewer && selected != null && selected.Alive)
            danger = gh != null ? HeroDanger(selected, gh) : MonsterDanger(selected, t.Garrison.Live());
        return (known, known ? ArmyDetail.Exact : ArmyDetail.Rough, gh?.Army ?? t.Garrison, gh, danger);
    }
}
