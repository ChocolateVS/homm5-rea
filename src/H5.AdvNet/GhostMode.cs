using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using H5.Core.IO;
using H5.Core.Numerics;
using H5.Core.Xdb;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.AdvNet;

// Ghost Mode (original multiplayer option "Selecting this option will enable a Ghost Mode"):
// while other players take their turns, your ghosts move over the map, spending energy, to hinder
// the active player.
//
// Ported from H5_Game.exe (NWorld::CGhost, CAdvMapGhost, CGhostEnchanted; addresses below):
//   * data: DefaultStats <GhostMode> lives at RPGStats+0xadc (serializer 009559c0): MaxSkillLevel,
//     EnergyReviveBase, EnergyRevivePerMinute, EnergyPerLevel, BaseVisibleRange, BaseMoveCost,
//     TouchObjectCost, DevourDiceSize, Revenge{LevelLosedBase, LevelLosedPerRevenge}.
//   * skills, in the exe's index order (004d4480): 0 Devour, 1 Haunt, 2 Possess, 3 Curse, 4 Revenge,
//     5 Speed. Each skill has a level and accumulated experience (CGhost+0x18, 8 bytes per skill).
//   * creation (00ca2a30): class start levels clamped to [1, MaxSkillLevel], experience set to the
//     threshold of that level; the default upgrade skill is the highest start level. At most 8 ghosts
//     per player (00ca2c30).
//   * experience to reach level L (00ca1320): EnergyPerLevel·(L·(L+1)/2 − 1).
//   * improving a skill (00ca18c0) invests energy as experience (capped at the max level's threshold)
//     and raises the level while the threshold of the next level is reached.
//   * energy (00ca1790, at the handover 00998060 → 0098d7d0): SET to EnergyReviveBase + whole minutes · EnergyRevivePerMinute;
//     spending (00ca12f0) fails when energy is insufficient; adding (00ca1350) has no cap.
//   * movement (00bc7b30, 00ca9a20): one step costs BaseMoveCost / Speed level, a diagonal step that
//     cost rounded ×√2.
//   * haunt (0044dac0): a haunted mine loses, per day and per haunting ghost, L/7 + T[L%7][day%7] with
//     T the exe's 7×7 spread table (00f2c850) — exactly L per week.
//   * curse (hero +0x228 read by the getters, 0044d5e0 / 0044d620 / 0044d670): each active cursing ghost lowers
//     attack, defence, spell power and knowledge by max(1, C/2) (00ca1580), morale by (C/2 − m + 1)/2 (00ca15d0) and luck
//     by (C/2 − m)/2 (00ca15f0), m = the hero's lowest base + worn primary skill (00b4c070).
//   * possess (0044d920, 0044db60): the player whose ghosts have the largest total Possess level controls
//     the stack; in combat, at each turn start of each of its creature stacks (008a6c40 → 008a19e0), on the combat RNG,
//     the creature's Σ((1 + 2·upgraded + tier) d4) against each of that player's ghosts' Σ(PossessLevel d4) in turn:
//     possessed for that activation when one ghost's sum is strictly larger — attack and defence doubled
//     (008a4800 / 008a22f0); see H5.Combat Battle.PossessionRoll.
//   * devour (00ca1da0, 00ca1ef0): ghost-versus-ghost contests roll Devour-level dice of 1..DevourDiceSize,
//     re-rolled up to 10 times on a tie.
//   * revenge (00ca1430): levels taken = round(power + 0.01), plus one with probability equal to the
//     remaining fraction, power = (RevengeLevel / n) · LevelLosedPerRevenge + LevelLosedBase.
//   * ghosts (advver7): one per player at the new-map start (0041ecd0 → 00bc8910, player vf 0x190) of the player's
//     race class, placed at its first hero (else 00bc7c00's object); more from soulstones (00a82c40 → 00a82570, a
//     class the player does not own yet, 00ca1c90). Ghosts are not bound to heroes (CGhost: player +0x24, class +0x30).
//   * touching a target (0044ed60, CGhostEnchanted vf 0x1c) by the ghost's mode (vf 0x40: 0 enchant, 0xf2 dispel,
//     0xf3 guard): the target's kind is curse (hero), possess (monster) or haunt (anything else); refusals in the
//     exe's order (GHOST_CANT_*), then TouchObjectCost (GHOST_NOT_ENOUGH_ENERGY), an enemy guard makes the ghost an
//     attacker (GHOST_ATTACKED, no moving: GHOST_CANNOT_MOVE_ATTACKING), then the pending list and its sign. No limit
//     on touches but energy; effects last until dispelled, purged or the target passes to the ghost's team.
//   * the per-turn processing 0044ecd0: attacks (Devour contests 00ca1ef0), dispels (0044e140, Revenge level loss
//     00ca1430 / 00ca2cc0), pending → active (0044ea50 / 0044eb90), own-team purge (0044e7c0).
// Not traced (docs/rules/AUDIT_ADVENTURE.md, row "Ghost actions"): the 5 s turn-end window, the touch trigger (taken: an adjacent tile), the
// ghost's own fog layer (0098f4e0(r, 1, 1, 0)), the command ids.

public sealed class GhostSkillDef
{
    public string Id = "";
    public string Name = "", Description = "";
}

public sealed class GhostClassDef
{
    public string Id = "";
    public string Town = "";
    public string Name = "";
    public string Character = "", Face = "", LargeFace = "", Selection = "";
    public Dictionary<string, int> StartLevels = new();
}

public sealed class GhostData
{
    public int MaxSkillLevel = 30, EnergyReviveBase = 2000, EnergyRevivePerMinute = 200, EnergyPerLevel = 1000,
        BaseVisibleRange = 12, BaseMoveCost = 200, TouchObjectCost = 500, DevourDiceSize = 3;
    public double RevengeLevelLostBase, RevengeLevelLostPerRevenge = 0.2;
    public List<GhostClassDef> Classes = new();
    public List<GhostSkillDef> Skills = new();

    public static GhostData Load(PakFileSystem fs, RpgStats stats)
    {
        var d = new GhostData
        {
            MaxSkillLevel = Math.Max(1, (int)stats.Get("GhostMode/MaxSkillLevel", 30)),
            EnergyReviveBase = Math.Max(0, (int)stats.Get("GhostMode/EnergyReviveBase", 2000)),
            EnergyRevivePerMinute = Math.Max(0, (int)stats.Get("GhostMode/EnergyRevivePerMinute", 200)),
            EnergyPerLevel = Math.Max(1, (int)stats.Get("GhostMode/EnergyPerLevel", 1000)),
            BaseVisibleRange = Math.Max(0, (int)stats.Get("GhostMode/BaseVisibleRange", 12)),
            BaseMoveCost = Math.Max(1, (int)stats.Get("GhostMode/BaseMoveCost", 200)),
            TouchObjectCost = Math.Max(0, (int)stats.Get("GhostMode/TouchObjectCost", 500)),
            DevourDiceSize = Math.Max(1, (int)stats.Get("GhostMode/DevourDiceSize", 3)),
            RevengeLevelLostBase = Math.Max(0, stats.Get("GhostMode/Revenge/LevelLosedBase", 0)),
            RevengeLevelLostPerRevenge = Math.Max(0, stats.Get("GhostMode/Revenge/LevelLosedPerRevenge", 0.2)),
        };
        var xdb = new XdbLoader(fs);
        const string dir = "GameMechanics/RefTables/GhostMode/";
        if (fs.Exists(dir + "Classes.xdb"))
            foreach (var item in xdb.Load(dir + "Classes.xdb").Root!.Element("objects")!.Elements("Item"))
            {
                var obj = item.Element("obj")!;
                var c = new GhostClassDef
                {
                    Id = (string?)item.Element("ID") ?? "",
                    Town = (string?)obj.Element("Town") ?? "",
                    Name = xdb.ReadText((string?)obj.Element("UI")?.Element("Name")?.Attribute("href"), dir + "Classes.xdb")?.Trim() ?? "",
                    Character = Href(obj.Element("Art")?.Element("Character"), dir),
                    Face = Href(obj.Element("Art")?.Element("Face"), dir),
                    LargeFace = Href(obj.Element("Art")?.Element("LargeFace"), dir),
                    Selection = Href(obj.Element("Art")?.Element("Selection"), dir),
                };
                foreach (var s in obj.Element("skills")?.Elements("Item") ?? Enumerable.Empty<XElement>())
                    c.StartLevels[(string?)s.Element("Skill") ?? ""] = s.Int("StartLevel", 1);
                d.Classes.Add(c);
            }
        if (fs.Exists(dir + "Skills.xdb"))
            foreach (var item in xdb.Load(dir + "Skills.xdb").Root!.Element("objects")!.Elements("Item"))
            {
                var obj = item.Element("obj")!;
                d.Skills.Add(new GhostSkillDef
                {
                    Id = (string?)item.Element("ID") ?? "",
                    Name = xdb.ReadText((string?)obj.Element("Name")?.Attribute("href"), dir + "Skills.xdb")?.Trim() ?? "",
                    Description = xdb.ReadText((string?)obj.Element("Description")?.Attribute("href"), dir + "Skills.xdb")?.Trim() ?? "",
                });
            }
        return d;
    }

    static string Href(XElement? e, string dir) => XdbRef.Parse((string?)e?.Attribute("href"), dir + "Classes.xdb").Path;

    public GhostClassDef ClassFor(string town) =>
        Classes.Find(c => c.Town == town) ?? Classes.FirstOrDefault() ?? new GhostClassDef { Id = "GHOST_CLASS_NONE" };
}

public static class GhostSkills
{
    public const string Devour = "GHOST_SKILL_DEVOUR", Haunt = "GHOST_SKILL_HAUNT", Possess = "GHOST_SKILL_POSSESS",
        Curse = "GHOST_SKILL_CURSE", Revenge = "GHOST_SKILL_REVENGE", Speed = "GHOST_SKILL_SPEED";
    /// <summary>The exe's skill index order (004d4480).</summary>
    public static readonly string[] All = { Devour, Haunt, Possess, Curse, Revenge, Speed };
}

/// <summary>Ghost mode formulas, as ported from H5_Game.exe (see the file header for addresses).</summary>
public static class GhostRules
{
    /// <summary>Experience needed to reach <paramref name="level"/> (00ca1320).</summary>
    public static int ExperienceFor(GhostData d, int level) => (d.EnergyPerLevel * level + d.EnergyPerLevel) * level / 2 - d.EnergyPerLevel;

    /// <summary>One step's energy cost: BaseMoveCost / Speed, a diagonal step rounded ×√2 (00bc7b30, 00ca9a20).</summary>
    public static int MoveCost(GhostData d, int speed, bool diagonal)
    {
        int step = d.BaseMoveCost / Math.Max(1, speed);
        return diagonal ? (int)Math.Round(step * 1.41421354f, MidpointRounding.ToEven) : step;
    }

    /// <summary>Energy revived by an enemy turn of <paramref name="elapsedMs"/> (00ca1790).</summary>
    public static int Revive(GhostData d, long elapsedMs) => d.EnergyReviveBase + (int)(elapsedMs / 60000) * d.EnergyRevivePerMinute;

    /// <summary>The exe's 7×7 spread table for haunted mines (00f2c850): row L%7 has L%7 ones over the week.</summary>
    static readonly int[,] HauntSpread =
    {
        { 0, 0, 0, 0, 0, 0, 0 },
        { 0, 0, 0, 1, 0, 0, 0 },
        { 0, 1, 0, 0, 0, 1, 0 },
        { 0, 1, 0, 1, 0, 1, 0 },
        { 1, 0, 1, 0, 1, 0, 1 },
        { 1, 0, 1, 1, 1, 0, 1 },
        { 1, 1, 1, 0, 1, 1, 1 },
    };

    /// <summary>Resources a ghost of Haunt level <paramref name="level"/> takes from a mine on <paramref name="day"/> (0044dac0).</summary>
    public static int HauntLoss(int level, int day) => HauntSpread[level % 7, ((day % 7) + 7) % 7] + level / 7;

    /// <summary>Primary-skill penalty of one cursing ghost (00ca1580).</summary>
    public static int CursePenalty(int curseLevel) => Math.Max(1, curseLevel / 2);

    /// <summary>One cursing ghost's term for hero getter slot 0x38 (primary), 0x3c (morale, 00ca15d0) or 0x40 (luck, 00ca15f0).</summary>
    public static int Curse(int curseLevel, int slot, int m) => slot switch
    {
        0x3c => (curseLevel / 2 - m + 1) / 2,
        0x40 => (curseLevel / 2 - m) / 2,
        _ => CursePenalty(curseLevel),
    };

    /// <summary>Sum of <paramref name="dice"/> rolls of 1..<paramref name="sides"/> (008c0540, 00ca13f0).</summary>
    public static int Dice(Rng rng, int dice, int sides)
    {
        int sum = 0;
        for (int i = 0; i < dice; i++) sum += 1 + rng.Next(Math.Max(1, sides));
        return sum;
    }

    /// <summary>Levels taken by a Revenge of <paramref name="revengeLevel"/> split <paramref name="n"/> ways (00ca1430).</summary>
    public static int RevengeLevels(GhostData d, Rng rng, int revengeLevel, int n)
    {
        if (n < 1) return 0;
        // 00ca1473..00ca14c9: FILD (level / n), FMUL per, FADD base (chopped), FADD 0.01f, FISTP under OR AH,0xc
        // (truncation); the draw (unsigned, + 2^32 when negative) · 2^-32, chopped, below chop(power − levels) → +1.
        float power = X87.Add(X87.Mul(revengeLevel / n, (float)d.RevengeLevelLostPerRevenge), (float)d.RevengeLevelLostBase);
        int levels = (int)X87.Add(power, 0.01f);
        if (rng.RangeX87(0f, 1f) < X87.Sub(power, levels)) levels++;
        return levels;
    }

    /// <summary>Dice the defending creature rolls against possession (0044db60): 1 + 2·upgraded + tier.</summary>
    public static int PossessResistDice(CreatureDef? c) => c == null ? 1 : 1 + (c.Upgrade ? 2 : 0) + c.Tier;
}

/// <summary>A player's ghost (NWorld::CGhost; player +0x24, class +0x30, energy +0xc). Not bound to a hero.</summary>
public sealed class Ghost
{
    public int Id;
    public int Owner;
    public string Class = "";
    public Tile Pos;
    /// <summary>The revived energy of this enemy turn (00ca1790 sets energy and the bar maximum to it) and what is spent.</summary>
    public int Revived, Spent;
    /// <summary>The attacking flag (+0x25: vf 0x44 sets, vf 0x48 reads, the revive clears it): no moving (00bc7f50).</summary>
    public bool Attacking;
    public Dictionary<string, int> Levels = new();
    public Dictionary<string, int> Experience = new();
    public string DefaultUpgrade = GhostSkills.Devour;
    /// <summary>
    /// The stored route (CAdvMapMovable's, set by CSetWalkPathCmd from 006007f0 and walked by CMoveCmd), from the ghost's
    /// tile to its end; null = none. <see cref="RouteTarget"/>: the object (or hero, <see cref="RouteHero"/>) it was searched
    /// to (00cebd50), touched on arrival; −1 = a tile.
    /// </summary>
    public List<Tile>? Route;
    public int RouteTarget = -1;
    public bool RouteHero;
    public int Level(string skill) => Levels.TryGetValue(skill, out var l) ? l : 0;
    public int Available => Math.Max(0, Revived - Spent);
}

/// <summary>One enchanting ghost on a target (a curse is read live by the hero's getters, <see cref="GhostMode.CurseSum"/>).</summary>
public sealed class GhostEnchanter
{
    public int Ghost;
}

/// <summary>
/// The enchantment part of a target object (CGhostEnchanted; interface vtable 00e0fd94, lists interface-relative):
/// +0x8 active enchanters, +0x14 active guards, +0x20 attackers, +0x2c pending guards, +0x38 curse type, +0x40 owner,
/// +0x44 pending enchanters, +0x50 pending dispellers.
/// </summary>
public sealed class GhostTarget
{
    public bool IsHero;
    public int Id;
    /// <summary>"curse" (hero, target vf 0x34 → vf 8 → vf 0x2c), "possess" (monster, vf 0x1c), else "haunt".</summary>
    public string Kind = "";
    public List<GhostEnchanter> Enchanters = new();
    public List<int> Guards = new(), Attackers = new(), PendingGuards = new(), PendingEnchanters = new(), PendingDispellers = new();
    public bool Empty => Enchanters.Count + Guards.Count + Attackers.Count + PendingGuards.Count + PendingEnchanters.Count + PendingDispellers.Count == 0;
}

public sealed class GhostSign
{
    public int Seq, Player, Type;
    public string Key = "";
    public Tile At;
}

public sealed class GhostMode
{
    public const int MaxGhostsPerPlayer = 8;
    readonly GhostData _d;
    readonly H5.Adventure.Engine.Adventure _g;
    public readonly List<Ghost> Ghosts = new();
    public readonly List<GhostTarget> Targets = new();
    public readonly List<GhostSign> Signs = new();
    /// <summary>Map player whose turn the ghosts are haunting; -1 when inactive.</summary>
    public int ActiveFor { get; private set; } = -1;
    long _turnStartMs, _prevTurnStartMs;
    int _nextId = 1, _signSeq;
    bool _started;

    public GhostMode(GhostData data, H5.Adventure.Engine.Adventure game)
    {
        _d = data;
        _g = game;
        // 0044dac0: a haunted mine yields Σ over its active enchanters of T[L % 7][day % 7] + L / 7 less; no owner filter
        // (0044e7c0 purges the owner's team's enchanters instead).
        game.MineIncomeHook = (obj, player, kind, amount) =>
        {
            int loss = TargetOf(false, obj) is { Kind: "haunt" } t
                ? t.Enchanters.Sum(e => Find(e.Ghost) is { } gh ? GhostRules.HauntLoss(gh.Level(GhostSkills.Haunt), _g.S.Day) : 0) : 0;
            int net = amount - loss;
            if (net >= 0) return net;
            var p = _g.S.Players.Find(x => x.Index == player);
            return p == null ? 0 : -Math.Min(-net, p.Purse[kind]);
        };
        game.SoulstoneHook = Soulstone;
        game.GhostCurseHook = (h, slot, m) => CurseSum(h.Id, slot, m);
        game.GhostPossessHook = PossessLevels;
    }

    public GhostData Data => _d;

    Ghost? Find(int id) => Ghosts.Find(x => x.Id == id);

    /// <summary>The ctor 00ca2a30: class start levels clamped to [1, MaxSkillLevel], experience at the threshold.</summary>
    Ghost NewGhost(int owner, GhostClassDef cls, Tile pos)
    {
        var gh = new Ghost { Id = _nextId++, Owner = owner, Class = cls.Id, Pos = pos };
        int best = 0;
        foreach (var skill in GhostSkills.All)
        {
            int lvl = Math.Clamp(cls.StartLevels.TryGetValue(skill, out var l) ? l : 1, 1, _d.MaxSkillLevel);
            gh.Levels[skill] = lvl;
            gh.Experience[skill] = GhostRules.ExperienceFor(_d, lvl);
            if (lvl > best) { best = lvl; gh.DefaultUpgrade = skill; }
        }
        Ghosts.Add(gh);
        Look(gh, gh.Pos);
        return gh;
    }

    // ---------------------------------------------------------------- the ghost fog layer
    // The player keeps a second fog grid set +0xc8 beside +0xbc (built by 004ffd30, all unexplored, only with Ghost Mode on).
    // vf 0x1b0 = 004fc170(tile, r, value, layer) → 004fc100 writes the byte into +0xc8 when layer is set, else +0xbc; of its
    // callers only the ghost's own vision passes layer 1: 0098f4e0(tile, IGhost vf 0x60 = 00ca1370 = RPGStats +0xaf0
    // BaseVisibleRange, 1, 1, mode 0 = this player only, no allies) at the ghost's creation 00bc87a0, placement 00bc7a80, every
    // tile change 00bc7b50 and the floor refresh 004fc9d0 (its ghost list); every other caller (heroes, towns, scripts, spells,
    // 004fca97 / 004fcb55, 008e2e80 / 008e36c0, 00426930, 00427100, 00451f90, 00b02740, 00b54770, 00c5fb50) passes layer 0.
    // The grid is never cleared. Read by vf 0x19c = 004fb7d0(floor) → 004fbf80(floor, player state vf 0x44 == 2): with the fog
    // flag +0x21c, +0xc8 for a player in ghost mode, +0xbc otherwise (+0xd4, all open, without the flag).
    readonly Dictionary<int, List<bool[]>> _fog = new();
    readonly Dictionary<int, int> _fogRev = new(), _fogSent = new();

    /// <summary>The ghost layer of a player's floor (row-major, the floor's width), or null when none of it was seen.</summary>
    public bool[]? FogOf(int player, int floor) =>
        _fog.TryGetValue(player, out var l) && floor >= 0 && floor < l.Count && l[floor].Length > 0 ? l[floor] : null;

    /// <summary>The placement 00bc7a80: the ghost stands on <paramref name="t"/> and reveals its ghost layer around it.</summary>
    public void Place(Ghost gh, Tile t)
    {
        gh.Pos = t;
        gh.Route = null;
        Look(gh, t);
    }

    /// <summary>004fc170 on layer 1: the disc dx² + dy² ≤ r² inside the floor without its border (as <c>Adventure.Reveal</c>).</summary>
    void Look(Ghost gh, Tile c)
    {
        var map = _g.Map;
        var f = map.Floor(c.Floor);
        if (f == null) return;
        if (!_fog.TryGetValue(gh.Owner, out var layers))
            _fog[gh.Owner] = layers = map.Floors.Select(x => x == null ? Array.Empty<bool>() : new bool[x.Width * x.Height]).ToList();
        var ex = layers[c.Floor];
        int r = _d.BaseVisibleRange, b = map.BorderSize, n = 0;
        for (int y = Math.Max(b, c.Y - r); y <= Math.Min(f.Height - b - 1, c.Y + r); y++)
            for (int x = Math.Max(b, c.X - r); x <= Math.Min(f.Width - b - 1, c.X + r); x++)
            {
                int dx = x - c.X, dy = y - c.Y;
                if (dx * dx + dy * dy > r * r) continue;
                int i = y * f.Width + x;
                if (!ex[i]) { ex[i] = true; n++; }
            }
        if (n > 0) _fogRev[gh.Owner] = _fogRev.GetValueOrDefault(gh.Owner) + 1;
    }

    /// <summary>The player's ghost layer for its view: "fogRev" always, "fog" (per floor, bits packed LSB first, base64) when
    /// it changed since the last view built for that player or <paramref name="full"/>.</summary>
    void FogView(JsonObject o, int me, bool full)
    {
        int rev = _fogRev.GetValueOrDefault(me);
        o["fogRev"] = rev;
        if (!_fog.TryGetValue(me, out var layers) || (!full && _fogSent.TryGetValue(me, out var sent) && sent == rev)) return;
        _fogSent[me] = rev;
        var arr = new JsonArray();
        foreach (var bits in layers) arr.Add(PackFog(bits));
        o["fog"] = arr;
    }

    static JsonObject PackFog(bool[] bits)
    {
        var packed = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++) if (bits[i]) packed[i >> 3] |= (byte)(1 << (i & 7));
        return new JsonObject { ["n"] = bits.Length, ["bits"] = Convert.ToBase64String(packed) };
    }

    /// <summary>Unpacks one floor of <see cref="FogView"/>.</summary>
    public static bool[] UnpackFog(JsonObject floor)
    {
        int n = (int?)floor["n"] ?? 0;
        var packed = Convert.FromBase64String((string?)floor["bits"] ?? "");
        var bits = new bool[n];
        for (int i = 0; i < n && (i >> 3) < packed.Length; i++) bits[i] = (packed[i >> 3] & (1 << (i & 7))) != 0;
        return bits;
    }

    /// <summary>
    /// The new-map start 0041ecd0 → 00bc8910: one ghost per player (player vf 0x190; taken as every human player), of the
    /// player's race class (00ca13b0), at the player's first hero (vf 0xc4 list), else its first town.
    /// </summary>
    void StartGhosts(IReadOnlySet<int> humanPlayers)
    {
        foreach (var p in _g.S.Players.Where(p => p.Alive && humanPlayers.Contains(p.Index)).OrderBy(p => p.Index))
        {
            Tile? pos = _g.S.Heroes.FirstOrDefault(h => h.Alive && h.Owner == p.Index)?.Pos;
            if (pos == null && _g.S.Towns.FirstOrDefault(t => t.Owner == p.Index) is { } town) pos = _g.Map.Objects[town.Object].Pos;
            if (pos is { } at) NewGhost(p.Index, _d.ClassFor(p.Race), at);
        }
    }

    /// <summary>
    /// Soulstone 00a82c40 (type 0xc): fewer than 8 ghosts → 00a82570 adds a ghost (00ca2c30) at the soulstone's own tile
    /// (its vf 0xa4; 00bc87a0) and GHOST_NEW_GAINED flies, else GHOST_CANT_TAKE_TOO_MANY. The class, 00ca1c90 on the world's
    /// generator (world vf 0x94): with a class the player does not own, one draw (vf 0x20) is made and ignored and the LAST
    /// unowned class in the table's order is taken (00ca1d62..00ca1d7b counts the unowned down from their number); with
    /// none, class = draw % classes (00ca1d38..00ca1d43).
    /// </summary>
    bool Soulstone(int player, Tile at)
    {
        if (Ghosts.Count(x => x.Owner == player) >= MaxGhostsPerPlayer)
        {
            Sign(player, "GHOST_CANT_TAKE_TOO_MANY", at, 0);
            return false;
        }
        var owned = Ghosts.Where(x => x.Owner == player).Select(x => x.Class).ToHashSet();
        var free = _d.Classes.Where(c => !owned.Contains(c.Id)).ToList();
        GhostClassDef cls;
        if (free.Count > 0) { _g.NextRand32(); cls = free[^1]; }
        else if (_d.Classes.Count > 0) cls = _d.Classes[(int)(_g.NextRand32() % (uint)_d.Classes.Count)];
        else cls = new GhostClassDef { Id = "GHOST_CLASS_NONE" };
        var gh = NewGhost(player, cls, at);
        if (ActiveFor >= 0 && player != ActiveFor) gh.Revived = GhostRules.Revive(_d, 0);
        Sign(player, "GHOST_NEW_GAINED", at, 2);
        return true;
    }

    void Sign(int player, string key, Tile at, int type)
    {
        Signs.Add(new GhostSign { Seq = ++_signSeq, Player = player, Key = key, At = at, Type = type });
        if (Signs.Count > 64) Signs.RemoveAt(0);
    }

    /// <summary>
    /// The handover (GiveTurnToNextPlayers 00998060, round start 0098f7a0): 0098d720 runs every target's processing
    /// (CGhostEnchanted vf 0x20 = 0044ecd0), then 0098d7d0(p) revives (IGhost vf 0x4c = 00ca1890 → 00ca1790, energy SET,
    /// attacking flag cleared) every ghost of the players now waiting (state 2): elapsed = the turn that just ended
    /// (now − world +0x104) for the others, the turn before its own (+0x104 − +0x108) for p, the player who was active;
    /// 0 at the first round (+0x104 = +0x108 = now). Then +0x108 = +0x104, +0x104 = now. The energy does not grow during a
    /// turn. Ours: the active player's ghosts are idle at 0 (the exe leaves them unrevived).
    /// </summary>
    public void BeginTurn(int active, IReadOnlySet<int> humanPlayers, long nowMs)
    {
        if (_restored) { _restored = false; return; }   // a loaded game resumes inside the saved turn: no handover
        bool first = !_started;
        if (first) { _started = true; StartGhosts(humanPlayers); }
        // 0098d680 (00998060 with Ghost Mode on, before the states change): every ghost of a player in state 2 (a human
        // waiting through the turn that ended) puts ALL its energy into its default skill (IGhost vf 0x24 → vf 0x54 =
        // 00ca18c0, capped at the experience still missing to the maximum level).
        if (!first && ActiveFor >= 0 && humanPlayers.Contains(ActiveFor))
            foreach (var gh in Ghosts.Where(x => x.Owner != ActiveFor && humanPlayers.Contains(x.Owner)))
                Improve(gh, gh.DefaultUpgrade, gh.Available);
        foreach (var t in Targets.ToList()) Process(t);
        Targets.RemoveAll(t => t.Empty);
        int previous = ActiveFor;
        ActiveFor = active;
        foreach (var gh in Ghosts)
        {
            if (gh.Owner == active) { gh.Revived = 0; gh.Spent = 0; gh.Attacking = false; continue; }
            long elapsed = first ? 0 : gh.Owner == previous ? _turnStartMs - _prevTurnStartMs : nowMs - _turnStartMs;
            gh.Revived = GhostRules.Revive(_d, Math.Max(0, elapsed));
            gh.Spent = 0;
            gh.Attacking = false;
        }
        _prevTurnStartMs = first ? nowMs : _turnStartMs;
        _turnStartMs = nowMs;
    }

    bool Spend(Ghost gh, int amount)
    {
        if (amount < 0 || amount > gh.Available) return false;
        gh.Spent += amount;
        return true;
    }

    /// <summary>Invests energy into a skill as experience (00ca18c0). Returns the energy actually spent.</summary>
    public int Improve(Ghost gh, string skill, int amount)
    {
        if (!GhostSkills.All.Contains(skill) || amount <= 0) return 0;
        int exp = gh.Experience.TryGetValue(skill, out var e) ? e : 0;
        amount = Math.Min(Math.Min(amount, GhostRules.ExperienceFor(_d, _d.MaxSkillLevel) - exp), gh.Available);
        if (amount <= 0 || !Spend(gh, amount)) return 0;
        gh.Experience[skill] = exp += amount;
        while (gh.Level(skill) < _d.MaxSkillLevel && GhostRules.ExperienceFor(_d, gh.Level(skill) + 1) <= exp)
            gh.Levels[skill] = gh.Level(skill) + 1;
        return amount;
    }

    /// <summary>Loses one level of a skill; experience drops to that level's threshold (00ca1ae0).</summary>
    void LoseLevel(Ghost gh, string skill)
    {
        if (gh.Level(skill) <= 1) return;
        gh.Levels[skill] = gh.Level(skill) - 1;
        gh.Experience[skill] = GhostRules.ExperienceFor(_d, gh.Level(skill));
    }

    /// <summary>
    /// <paramref name="n"/> levels, one at a time while a skill is above 1 (00ca2f00 / 00ca2fa0), each by 00ca2cc0 (a dispel:
    /// <paramref name="preferred"/> = the curse type's skill) or 00ca2db0 (a Devour contest, <paramref name="preferred"/> null:
    /// the group Devour, Revenge, Speed — the exe's indices 0, 4, 5): the highest level above 1 within the preferred
    /// skills when one is above 1, else the highest above 1; among ties the k-th in index order with k = draw % ties (the
    /// draw is made for one candidate too).
    /// </summary>
    internal void LoseLevels(Ghost gh, int n, string? preferred)
    {
        bool Pref(string s) => preferred != null ? s == preferred
            : s == GhostSkills.Devour || s == GhostSkills.Revenge || s == GhostSkills.Speed;
        for (int i = 0; i < n; i++)
        {
            int best = 0, count = 0;
            bool bestPref = false;
            foreach (var s in GhostSkills.All)
            {
                int lv = gh.Level(s);
                bool p = Pref(s);
                if (lv <= 1 || (count > 0 && bestPref && !p)) continue;
                if (count == 0 || p != bestPref || lv > best) { best = lv; bestPref = p; count = 1; }
                else if (lv == best) count++;
            }
            if (count == 0) return;
            int k = (int)(_g.S.Rng.NextU64() % (ulong)count);
            foreach (var s in GhostSkills.All)
                if (gh.Level(s) == best && Pref(s) == bestPref && k-- == 0) { LoseLevel(gh, s); break; }
        }
    }

    static string? SkillOf(string kind) => kind switch
    {
        "haunt" => GhostSkills.Haunt, "curse" => GhostSkills.Curse, "possess" => GhostSkills.Possess, _ => null,
    };

    int TeamOf(int player) => _g.S.Players.Find(p => p.Index == player)?.Team ?? -1 - player;
    /// <summary>The ghost's vf 8 = 00ca1740: the two players' teams (vf 0x14) differ.</summary>
    bool Enemies(int a, int b) => TeamOf(a) != TeamOf(b);
    bool EnemyGhost(int ghostId, Ghost of) => Find(ghostId) is { } x && Enemies(x.Owner, of.Owner);

    GhostTarget? TargetOf(bool hero, int id) => Targets.Find(t => t.IsHero == hero && t.Id == id);

    int OwnerOf(GhostTarget t) => t.IsHero ? _g.S.Hero(t.Id)?.Owner ?? -1 : _g.S.Town(t.Id)?.Owner ?? _g.S.Obj(t.Id)?.Owner ?? -1;

    Tile PosOf(GhostTarget t) => t.IsHero ? _g.S.Hero(t.Id)?.Pos ?? default : _g.Map.Objects[t.Id].Pos;

    public string? Command(int player, JsonObject c)
    {
        if (ActiveFor < 0 || player == ActiveFor) return "ghost mode is not active for you";
        var gh = Ghosts.Find(x => x.Id == (int?)c["ghost"] && x.Owner == player);
        if (gh == null) return "no such ghost";
        switch ((string?)c["action"])
        {
            case "path":
            {
                // CSetWalkPathCmd from the click handler 006007f0 (state 2: the selected ghost, 006038a0): the route to a tile
                // (00ceb710) or to an object / hero (00cebd50); none clears the stored one.
                bool hero = c["hero"] != null, obj = c["object"] != null;
                Tile to;
                int id = -1;
                if (hero || obj)
                {
                    id = (int?)(hero ? c["hero"] : c["object"]) ?? -1;
                    if (hero ? _g.S.Hero(id) is not { Alive: true } : id < 0 || id >= _g.Map.Objects.Count || _g.S.Obj(id) is { Removed: true })
                        return hero ? "no such hero" : "no such object";
                    to = hero ? _g.S.Hero(id)!.Pos : _g.Map.Objects[id].Pos;
                }
                else
                {
                    to = new Tile((int)c["x"]!, (int)c["y"]!, (int?)c["floor"] ?? gh.Pos.Floor);
                    var f = _g.Map.Floor(to.Floor);
                    if (f == null || !f.InBounds(to.X, to.Y)) return "outside the map";
                }
                gh.Route = PathFor(gh, to);
                gh.RouteTarget = gh.Route == null ? -1 : id;
                gh.RouteHero = gh.Route != null && hero;
                return null;
            }
            case "go":
                // CMoveCmd (005d51c0: the second click on the route's end in 006007f0, or MoveHero 006049d0 → vf 0x1c route
                // and the movable's vf 0x48).
                return Go(gh);
            case "move":
            {
                // Test hook: the route to a tile and its walk at once.
                var err = Command(player, new JsonObject { ["ghost"] = gh.Id, ["action"] = "path", ["x"] = c["x"]?.DeepClone(), ["y"] = c["y"]?.DeepClone(), ["floor"] = c["floor"]?.DeepClone() });
                return err ?? Go(gh);
            }
            case "upgrade":
            {
                var skill = (string?)c["skill"] ?? gh.DefaultUpgrade;
                if (!GhostSkills.All.Contains(skill)) return "invalid ghost skill";
                if (gh.Level(skill) >= _d.MaxSkillLevel) return "skill at maximum";
                int need = GhostRules.ExperienceFor(_d, gh.Level(skill) + 1) - (gh.Experience.TryGetValue(skill, out var e) ? e : 0);
                int amount = (int?)c["amount"] ?? need;
                if (amount > gh.Available) return "not enough energy";
                return Improve(gh, skill, amount) > 0 ? null : "not enough energy";
            }
            case "default":
            {
                var skill = (string?)c["skill"] ?? "";
                if (!GhostSkills.All.Contains(skill)) return "invalid ghost skill";
                gh.DefaultUpgrade = skill;
                return null;
            }
            case "dismiss":
                Purge(gh.Id);
                Ghosts.Remove(gh);
                return null;
            case "touch":
            case "dispel":
            case "guard":
            {
                bool hero = c["hero"] != null;
                int id = (int?)(hero ? c["hero"] : c["object"]) ?? -1;
                string kind;
                if (hero)
                {
                    if (_g.S.Hero(id) is not { Alive: true }) return "no such hero";
                    kind = "curse";
                }
                else
                {
                    if (id < 0 || id >= _g.Map.Objects.Count || _g.S.Obj(id) is { Removed: true }) return "no such object";
                    kind = _g.Map.Objects[id].Kind == ObjectKind.Monster ? "possess" : "haunt";
                }
                var t = TargetOf(hero, id) ?? new GhostTarget { IsHero = hero, Id = id, Kind = kind };
                if (WalkTo(gh, PosOf(t)) is { } walk) return walk.Length == 0 ? null : walk;
                // 00bc8290 (CAdvMapGhost vf 0x28, the arrival): enchant vf 0x1c = 0044ed60 in the ghost's mode, then IGhost
                // vf 0x3c(0) — the mode (set by CGhostCastSpell 004282e0) lasts for this one touch.
                var err = Touch(gh, t, (string)c["action"]! switch { "dispel" => 0xf2, "guard" => 0xf3, _ => 0 });
                if (err == null && !Targets.Contains(t)) Targets.Add(t);
                return err;
            }
            default: return "unknown ghost action";
        }
    }

    /// <summary>The ghost's route to a tile (<see cref="H5.Adventure.Engine.Adventure.FindGhostPath"/>) over its owner's ghost layer.</summary>
    List<Tile>? PathFor(Ghost gh, Tile to)
    {
        var f = _g.Map.Floor(to.Floor);
        var layer = FogOf(gh.Owner, to.Floor);
        return _g.FindGhostPath(gh.Owner, gh.Pos, to, StepBase(gh), t => layer != null && f != null && layer[t.Y * f.Width + t.X]);
    }

    /// <summary>IGhost vf 0x10 = 00bc7b30: BaseMoveCost / Speed level.</summary>
    int StepBase(Ghost gh) => GhostRules.MoveCost(_d, gh.Level(GhostSkills.Speed), false);

    /// <summary>
    /// CMoveCmd on the ghost: its stored route is walked (<see cref="Walk"/>); a route searched to an object or hero ends
    /// on the node before it with the touch 00bc8290 (CAdvMapGhost vf 0x28: enchant vf 0x1c = 0044ed60, mode 0).
    /// </summary>
    string? Go(Ghost gh)
    {
        if (gh.Attacking) return Refuse(gh, "GHOST_CANNOT_MOVE_ATTACKING", gh.Pos, 0);
        if (gh.Route is not { Count: > 1 } route) return "no route";
        GhostTarget? t = null;
        if (gh.RouteTarget >= 0)
        {
            bool alive = gh.RouteHero ? _g.S.Hero(gh.RouteTarget) is { Alive: true } : _g.S.Obj(gh.RouteTarget) is not { Removed: true };
            if (alive) t = TargetOf(gh.RouteHero, gh.RouteTarget) ?? NewTarget(gh.RouteHero, gh.RouteTarget);
        }
        if (t != null && Near(gh.Pos, PosOf(t)) && route[^1] == PosOf(t))
        {
            gh.Route = null;
            return TouchAndKeep(gh, t, 0);
        }
        var err = Walk(gh, route, t != null && route[^1] == PosOf(t));
        if (err != null || gh.Route != null || t == null) return err;
        return TouchAndKeep(gh, t, 0);
    }

    GhostTarget NewTarget(bool hero, int id) => new()
    {
        IsHero = hero, Id = id, Kind = hero ? "curse" : _g.Map.Objects[id].Kind == ObjectKind.Monster ? "possess" : "haunt",
    };

    string? TouchAndKeep(Ghost gh, GhostTarget t, int mode)
    {
        var err = Touch(gh, t, mode);
        if (err == null && !Targets.Contains(t)) Targets.Add(t);
        return err;
    }

    /// <summary>
    /// The walk of a route (CAdvMapGhost moves as a CAdvMapMovable): every step is priced through IGhost vf 0x50 (00bc7d20)
    /// with 00ca9a20(vf 0x10, diagonal, the energy left) and taken as far as the energy goes (00bc7e00 counts the steps it
    /// can pay); every tile change reveals the ghost layer (00bc7b50). <paramref name="stopBefore"/>: an object stands on the
    /// last node (00bc7cb0 → 008d9d80), the ghost stops on the node before it (008dffd0). The walked part leaves the stored
    /// route (null once it is all walked). Can't move at all → 00bc7f50's sign (attacking) or HERO_NO_MOVEPOINTS (008db000).
    /// </summary>
    string? Walk(Ghost gh, List<Tile> route, bool stopBefore)
    {
        if (gh.Attacking) return Refuse(gh, "GHOST_CANNOT_MOVE_ATTACKING", gh.Pos, 0);
        int end = stopBefore ? route.Count - 2 : route.Count - 1, i = 0;
        int stepBase = StepBase(gh);
        while (i < end)
        {
            var next = route[i + 1];
            var cur = route[i];
            int cost = H5.Adventure.Engine.Adventure.GhostStep(stepBase, next.X != cur.X && next.Y != cur.Y, gh.Available);
            if (!Spend(gh, cost)) break;
            i++;
            gh.Pos = next;
            Look(gh, next);
        }
        if (i == 0 && end > 0) return Refuse(gh, "HERO_NO_MOVEPOINTS", gh.Pos, 0);
        gh.Route = i >= end ? null : route.GetRange(i, route.Count - i);
        return null;
    }

    /// <summary>
    /// The walk to a touched target of CGhostCastSpell (00601820; execute 004282e0 sets the ghost's mode and sends the walk):
    /// the ghost's route to the target's tile, walked to the node before it. Nothing to walk → null; a walk cut short ends
    /// without a touch (returns ""); no route → "no route".
    /// </summary>
    string? WalkTo(Ghost gh, Tile target)
    {
        if (Near(gh.Pos, target)) return null;
        if (gh.Pos.Floor != target.Floor) return "another floor";
        if (gh.Attacking) return Refuse(gh, "GHOST_CANNOT_MOVE_ATTACKING", gh.Pos, 0);
        if (PathFor(gh, target) is not { Count: > 1 } path) return "no route";
        var err = Walk(gh, path, true);
        if (err != null) return err;
        bool arrived = gh.Route == null;
        gh.Route = null;
        return arrived ? null : "";
    }

    string Refuse(Ghost gh, string key, Tile at, int type)
    {
        Sign(gh.Owner, key, at, type);
        return key;
    }

    /// <summary>The touch handler 0044ed60 (CGhostEnchanted vf 0x1c) with the ghost's mode (vf 0x40: 0, 0xf2 dispel, 0xf3 guard).</summary>
    string? Touch(Ghost gh, GhostTarget t, int mode)
    {
        var at = PosOf(t);
        if (mode == 0)
        {
            // 0044d7c0: an owned target must not be the ghost's team's; then neither pending nor active already.
            int owner = OwnerOf(t);
            if ((owner >= 1 && !Enemies(owner, gh.Owner)) || t.PendingEnchanters.Contains(gh.Id) || t.Enchanters.Any(e => e.Ghost == gh.Id))
                return Refuse(gh, t.Kind switch { "curse" => "GHOST_CANT_CURSE", "possess" => "GHOST_CANT_POSSESS", _ => "GHOST_CANT_HAUNT" }, at, 1);
        }
        else if (mode == 0xf2)
        {
            // vf 0x10 = 0044d750: some active enchanter is the ghost's enemy; not already dispelling.
            if (!t.Enchanters.Any(e => EnemyGhost(e.Ghost, gh)) || t.PendingDispellers.Contains(gh.Id))
                return Refuse(gh, "GHOST_CANT_DISPEL", at, 1);
        }
        else if (t.Guards.Contains(gh.Id) || t.PendingGuards.Contains(gh.Id))   // vf 0xc = 0044d560
            return Refuse(gh, "GHOST_CANT_GUARD", at, 1);
        if (!Spend(gh, _d.TouchObjectCost)) return Refuse(gh, "GHOST_NOT_ENOUGH_ENERGY", at, 0);
        // vf 8 = 0044d890: an enemy guard holds the target → the ghost attacks it (resolved by the next processing).
        if (!gh.Attacking && t.Guards.Any(x => EnemyGhost(x, gh)))
        {
            gh.Attacking = true;
            t.Attackers.Add(gh.Id);
            Sign(gh.Owner, "GHOST_ATTACKED", at, 2);
        }
        switch (mode)
        {
            case 0:
                t.PendingEnchanters.Add(gh.Id);
                Sign(gh.Owner, t.Kind switch { "curse" => "GHOST_CURSE", "possess" => "GHOST_POSSESS", _ => "GHOST_HAUNT" }, at, 2);
                break;
            case 0xf2:
                t.PendingDispellers.Add(gh.Id);
                Sign(gh.Owner, "GHOST_DISPELED", at, 2);
                break;
            default:
                t.PendingGuards.Add(gh.Id);
                Sign(gh.Owner, "GHOST_GUARDED", at, 2);
                break;
        }
        return null;
    }

    /// <summary>The per-turn processing 0044ecd0 (CGhostEnchanted vf 0x20), in the exe's order.</summary>
    void Process(GhostTarget t)
    {
        // 0044def0: every attacker meets an enemy guard (0044d8b0) in a Devour contest.
        foreach (int aid in t.Attackers.ToList())
        {
            if (Find(aid) is not { } a) continue;
            int gid = t.Guards.FirstOrDefault(x => EnemyGhost(x, a), -1);
            if (Find(gid) is not { } g) continue;
            if (DevourContest(a, g)) t.Guards.Remove(gid);
            else
            {
                t.PendingGuards.Remove(aid);
                t.PendingEnchanters.Remove(aid);
                t.PendingDispellers.Remove(aid);
            }
        }
        t.Attackers.Clear();
        // 0044e140: each pending dispeller removes every enemy active enchanter; each loses Revenge(dispeller, 1) levels.
        foreach (int did in t.PendingDispellers)
        {
            if (Find(did) is not { } d) continue;
            foreach (var e in t.Enchanters.Where(e => EnemyGhost(e.Ghost, d)).ToList())
            {
                RemoveEnchanter(t, e);
                if (Find(e.Ghost) is { } victim)
                    LoseLevels(victim, GhostRules.RevengeLevels(_d, _g.S.Rng, d.Level(GhostSkills.Revenge), 1), SkillOf(t.Kind));
            }
        }
        t.PendingDispellers.Clear();
        // 0044ea50 / 0044eb90: the pending enchanters and guards become active.
        foreach (int id in t.PendingEnchanters)
            if (Find(id) is { } gh) AddEnchanter(t, gh);
        t.PendingEnchanters.Clear();
        t.Guards.AddRange(t.PendingGuards.Where(id => !t.Guards.Contains(id)));
        t.PendingGuards.Clear();
        // 0044e7c0: enchanters of the target's owner's team drop off.
        int owner = OwnerOf(t);
        if (owner >= 1)
            foreach (var e in t.Enchanters.Where(e => Find(e.Ghost) is { } x && !Enemies(x.Owner, owner)).ToList()) RemoveEnchanter(t, e);
    }

    void AddEnchanter(GhostTarget t, Ghost gh)
    {
        t.Enchanters.Add(new GhostEnchanter { Ghost = gh.Id });
    }

    void RemoveEnchanter(GhostTarget t, GhostEnchanter e) => t.Enchanters.Remove(e);

    /// <summary>
    /// The hero's CGhostEnchanted sums (0044d5e0 / 0044d620 / 0044d670): Σ over its active enchanters of ghost vf 0x6c =
    /// 00ca1580 max(1, C / 2) (slot 0x38: all four primary skills), vf 0x70 = 00ca15d0 (C / 2 − m + 1) / 2 (0x3c, morale),
    /// vf 0x74 = 00ca15f0 (C / 2 − m) / 2 (0x40, luck); C = the ghost's current Curse level.
    /// </summary>
    public int CurseSum(int heroId, int slot, int m)
    {
        int sum = 0;
        if (TargetOf(true, heroId) is { } t)
            foreach (var e in t.Enchanters)
                if (Find(e.Ghost) is { } gh)
                    sum += GhostRules.Curse(gh.Level(GhostSkills.Curse), slot, m);
        return sum;
    }

    /// <summary>0044e920: a ghost leaves every list of every target.</summary>
    void Purge(int id)
    {
        foreach (var t in Targets)
        {
            foreach (var e in t.Enchanters.Where(e => e.Ghost == id).ToList()) RemoveEnchanter(t, e);
            t.Guards.Remove(id); t.Attackers.Remove(id); t.PendingGuards.Remove(id); t.PendingEnchanters.Remove(id); t.PendingDispellers.Remove(id);
        }
        Targets.RemoveAll(t => t.Empty);
    }

    /// <summary>
    /// 00ca1ef0: both roll Devour (vf 0x64 = 00ca1da0), re-rolled while tied, at most 10 times; the attacker wins only
    /// when strictly higher. The loser loses Revenge(the winner's Revenge, 1) levels, the winner Revenge(the loser's, 2)
    /// (00ca2fa0 / 00ca2db0), and the loser's energy is spent to zero.
    /// </summary>
    bool DevourContest(Ghost attacker, Ghost defender)
    {
        int a = 0, d = 0;
        for (int i = 0; i < 10 && a == d; i++)
        {
            a = GhostRules.Dice(_g.S.Rng, attacker.Level(GhostSkills.Devour), _d.DevourDiceSize);
            d = GhostRules.Dice(_g.S.Rng, defender.Level(GhostSkills.Devour), _d.DevourDiceSize);
        }
        var (win, lose) = a > d ? (attacker, defender) : (defender, attacker);
        int lost = GhostRules.RevengeLevels(_d, _g.S.Rng, win.Level(GhostSkills.Revenge), 1);
        int won = GhostRules.RevengeLevels(_d, _g.S.Rng, lose.Level(GhostSkills.Revenge), 2);
        LoseLevels(lose, lost, null);
        LoseLevels(win, won, null);
        lose.Spent = lose.Revived;
        return a > d;
    }

    static bool Near(Tile a, Tile b) => a.Floor == b.Floor && Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1;

    /// <summary>
    /// The Possess levels the neutral stack on map object <paramref name="obj"/> rolls against in a battle the player
    /// <paramref name="attacker"/> starts (<see cref="H5.Combat.BattleState.GhostPossess"/>): the possessor 0044d920 —
    /// among the active enchanters whose player is active (vf 0x6c == 1; taken as every ghost owner) on another team than
    /// the attacker's (combat vf 0x84(1), the attacking army), the player with the largest Σ Possess (strictly larger
    /// wins, so the lowest index on a tie) — then that player's enchanters in list order (0044db60's loop). Empty when no
    /// ghost possesses it: in a Ghost Mode game every map monster has the enchant interface (004ef500), so the combat still
    /// logs each activation's failed possession (008a19e0). The roll itself is the combat's (008a6c40 → 008a19e0).
    /// </summary>
    public int[]? PossessLevels(int obj, int attacker)
    {
        if (TargetOf(false, obj) is not { Kind: "possess" } t) return [];
        var mine = t.Enchanters.Select(e => Find(e.Ghost)).OfType<Ghost>().Where(x => Enemies(x.Owner, attacker)).ToList();
        if (mine.Count == 0) return [];
        var best = mine.GroupBy(x => x.Owner).Select(g => (Player: g.Key, Sum: g.Sum(x => x.Level(GhostSkills.Possess))))
            .OrderByDescending(x => x.Sum).ThenBy(x => x.Player).First();
        if (best.Sum <= 0) return [];
        return mine.Where(x => x.Owner == best.Player).Select(x => x.Level(GhostSkills.Possess)).ToArray();
    }

    // ---------------------------------------------------------------- saves
    // The exe saves its ghosts with the world: CGhost (factory 00ca34d0, type id 0x0c2743c0) and CAdvMapGhost (00bc9280,
    // 0x0c273c80) are registered with the object factory 00c1ae00 by the static initializers 00de2130 / 00dd9560, and CGhost's
    // serializer (vtable 00e92ad4 slot 3 = 00ca3190) writes tags 1..10 (its owner, its skills list 00ca3270 at tag 6, the
    // energy and the flags). Ours: the ghosts, the enchanted targets' lists and the turn times go into the network save; the
    // flying signs are not kept. The ghost fog layer is saved as the exe's player does: CPlayer's serializer (vtable 00e1a078
    // slot 3 = 00501940) writes the grid sets +0xbc (tag 0x12), +0xc8 (the ghost layer, tag 0x13) and +0xd4 (tag 0x14) with
    // 00503730.
    sealed class SaveDto
    {
        public List<Ghost> Ghosts { get; set; } = new();
        public List<GhostTarget> Targets { get; set; } = new();
        public int ActiveFor { get; set; } = -1;
        public long TurnElapsedMs { get; set; }
        public long PrevTurnMs { get; set; }
        public int NextId { get; set; } = 1;
        public int SignSeq { get; set; }
        public bool Started { get; set; }
        /// <summary>The ghost layers: player → per floor, the bits packed as in the view ("n" / "bits").</summary>
        public Dictionary<int, List<JsonObject>> Fog { get; set; } = new();
    }

    static readonly System.Text.Json.JsonSerializerOptions SaveJson = new() { IncludeFields = true };
    bool _restored;

    /// <summary>The Ghost Mode state for a network save at session time <paramref name="nowMs"/>.</summary>
    public JsonObject Snapshot(long nowMs) => System.Text.Json.JsonSerializer.SerializeToNode(new SaveDto
    {
        Ghosts = Ghosts, Targets = Targets, ActiveFor = ActiveFor, NextId = _nextId, SignSeq = _signSeq, Started = _started,
        TurnElapsedMs = _started ? nowMs - _turnStartMs : 0, PrevTurnMs = _started ? _turnStartMs - _prevTurnStartMs : 0,
        Fog = _fog.ToDictionary(kv => kv.Key, kv => kv.Value.Select(PackFog).ToList()),
    }, SaveJson)!.AsObject();

    /// <summary>Restores <see cref="Snapshot"/> at session time <paramref name="nowMs"/>; the next <see cref="BeginTurn"/> (the
    /// loaded game's own turn) is not a handover.</summary>
    public void Restore(JsonObject o, long nowMs)
    {
        var d = o.Deserialize<SaveDto>(SaveJson) ?? throw new InvalidOperationException("bad ghost mode save");
        Ghosts.Clear(); Ghosts.AddRange(d.Ghosts);
        Targets.Clear(); Targets.AddRange(d.Targets);
        Signs.Clear();
        ActiveFor = d.ActiveFor;
        _nextId = d.NextId;
        _signSeq = d.SignSeq;
        _started = d.Started;
        _turnStartMs = nowMs - d.TurnElapsedMs;
        _prevTurnStartMs = _turnStartMs - d.PrevTurnMs;
        _restored = d.Started;
        _fog.Clear(); _fogSent.Clear();
        foreach (var (player, floors) in d.Fog)
        {
            _fog[player] = floors.Select(UnpackFog).ToList();
            _fogRev[player] = _fogRev.GetValueOrDefault(player) + 1;
        }
    }

    /// <summary>What a player sees of ghost mode: its own ghosts fully; other ghosts on explored tiles; its signs.</summary>
    public JsonObject ViewFor(int me, AdvMap map, bool fullFog = false)
    {
        var mine = _g.S.Players.Find(p => p.Index == me);
        var ghosts = new JsonArray();
        foreach (var gh in Ghosts)
        {
            bool own = gh.Owner == me;
            if (!own && (mine == null || !ViewFilter.Sees(map, mine, gh.Pos))) continue;
            var o = new JsonObject { ["ghost"] = gh.Id, ["owner"] = gh.Owner, ["class"] = gh.Class, ["x"] = gh.Pos.X, ["y"] = gh.Pos.Y, ["floor"] = gh.Pos.Floor };
            if (own)
            {
                o["energy"] = gh.Available;
                o["revived"] = gh.Revived;
                o["attacking"] = gh.Attacking;
                o["default"] = gh.DefaultUpgrade;
                if (gh.Route is { Count: > 1 } route)
                    o["route"] = new JsonArray(route.Skip(1).Select(t => (JsonNode)new JsonArray(t.X, t.Y)).ToArray());
                var lv = new JsonObject();
                var xp = new JsonObject();
                foreach (var skill in GhostSkills.All)
                {
                    lv[skill] = gh.Level(skill);
                    xp[skill] = gh.Experience.TryGetValue(skill, out var e) ? e : 0;
                }
                o["levels"] = lv;
                o["experience"] = xp;
            }
            ghosts.Add(o);
        }
        var effects = new JsonArray();
        foreach (var t in Targets)
        {
            bool ownTarget = OwnerOf(t) == me;
            JsonArray Mine(IEnumerable<int> ids) => new(ids.Where(id => Find(id)?.Owner == me).Select(id => (JsonNode)id).ToArray());
            var enchanters = Mine(t.Enchanters.Select(e => e.Ghost));
            var o = new JsonObject
            {
                ["kind"] = t.Kind, [t.IsHero ? "hero" : "object"] = t.Id,
                ["enchanters"] = enchanters, ["pending"] = Mine(t.PendingEnchanters), ["guards"] = Mine(t.Guards.Concat(t.PendingGuards)),
                ["dispelling"] = Mine(t.PendingDispellers),
            };
            // For the client's aim (0044d4a0: an enemy active enchanter for a dispel) and cursor (005ffe90 action 7: an
            // enemy active guard, enchant vf 8 = 0044d890), as the exe's client reads its own copy of the world.
            int enemyEnchanters = t.Enchanters.Count(e => Find(e.Ghost) is { } x && Enemies(x.Owner, me));
            int enemyGuards = t.Guards.Count(id => Find(id) is { } x && Enemies(x.Owner, me));
            o["enemyEnchanters"] = enemyEnchanters;
            o["enemyGuards"] = enemyGuards;
            if (enchanters.Count + ((JsonArray)o["pending"]!).Count + ((JsonArray)o["guards"]!).Count + ((JsonArray)o["dispelling"]!).Count
                + enemyEnchanters + enemyGuards > 0 || ownTarget)
                effects.Add(o);
        }
        var signs = new JsonArray();
        foreach (var s in Signs.Where(s => s.Player == me))
            signs.Add(new JsonObject { ["seq"] = s.Seq, ["key"] = s.Key, ["type"] = s.Type, ["x"] = s.At.X, ["y"] = s.At.Y, ["floor"] = s.At.Floor });
        var view = new JsonObject
        {
            ["activeFor"] = ActiveFor,
            ["ghosts"] = ghosts,
            ["effects"] = effects,
            ["signs"] = signs,
            ["maxLevel"] = _d.MaxSkillLevel,
            ["energyPerLevel"] = _d.EnergyPerLevel,
            ["touchCost"] = _d.TouchObjectCost,
        };
        FogView(view, me, fullFog);
        return view;
    }
}
