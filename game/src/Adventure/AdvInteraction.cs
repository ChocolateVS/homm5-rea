using Godot;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using HeroState = H5.Adventure.State.HeroState;

namespace H5Reborn.Adventure;

/// <summary>
/// Adventure-map object interaction as H5_Game.exe does it: the object under the mouse is the one whose
/// model the ray hits (005913b0), falling back to the object on / covering the tile; the action and the
/// route go to its entrance (00600060 → 00cebd50, <see cref="H5.Adventure.Engine.Adventure.Target"/>);
/// the hover handler 0059e1f0 turns the action into the cursor; the click handler 00597640 plots on the
/// first click and moves when the same pick (tile and object) is clicked again.
/// </summary>
public partial class AdventureScreen
{
    (Tile Tile, int Object, int Hero)? _plotPick;

    /// <summary>
    /// The object or hero under the mouse (005913b0): the model the ray hits first (heroes included), else — nothing
    /// or a static hit — the tile fallback (<see cref="H5.Adventure.Engine.Adventure.PickAtTile"/>).
    /// </summary>
    public (MapObject? Object, HeroState? Hero) PickFull(Vector2 screen, Tile tile)
    {
        var (idx, heroId) = World.PickModel(World.Camera.ProjectRayOrigin(screen), World.Camera.ProjectRayNormal(screen));
        if (heroId >= 0 && Session.S.Heroes.Find(h => h.Id == heroId) is { Alive: true, Garrisoned: false } ph)
            return (null, ph);
        if (idx >= 0 && idx < Session.Map.Objects.Count && Session.Map.Objects[idx] is { } o && o.Kind != ObjectKind.Static
            && (o.ActiveTiles.Any(World.IsExplored) || World.IsExplored(o.Pos)))
            return (o, null);
        return Session.Game.PickAtTile(tile);
    }

    /// <summary>
    /// 00600e70 on an unexplored cell (the player's explored grid of the floor, player vf 0x19c, byte 0): action 8 —
    /// CANT_CAST, and a click does nothing — unless the pick found an object one of whose cells (vf 0xb4 / vf 0xb8 lists)
    /// the player has explored (player vf 0x1a4 = 004fbfe0 false); then the cell is handled as any other.
    /// </summary>
    bool HiddenCell(Vector2 screen, Tile tile)
    {
        if (World.IsExplored(tile)) return false;
        var (o, h) = PickFull(screen, tile);
        if (h != null) return !World.IsExplored(h.Pos);
        return o == null || !(o.ActiveTiles.Any(World.IsExplored) || o.BlockedTiles.Any(World.IsExplored) || World.IsExplored(o.Pos));
    }

    /// <summary>The object under the mouse (<see cref="PickFull"/>; null when a hero is picked).</summary>
    public MapObject? PickAt(Vector2 screen, Tile tile) => PickFull(screen, tile).Object;

    /// <summary>The action for the selected hero pointing at a screen position over a map tile.</summary>
    AdvTarget HoverTarget(Vector2 screen, Tile tile)
    {
        var (o, h) = PickFull(screen, tile);
        return Session.Game.Target(Session.Human.Index, Selected, tile, o, h);
    }

    /// <summary>
    /// Boat cases of the cursor switch (0059e594, byte table 0059e6bc): action 6 (visit) goes to 0059e5a7, which
    /// shows the UNBOARD family (14) when the route lands (action +0x39) or the hero sails (hero movement type 2);
    /// moves (0) go to 0059e5d3: landing → 14, sailing → SHIP_MOVE (12) — already decided by Adventure.Target;
    /// action 5 (a script-disabled object in DISABLED_INTERACT mode) shares 0059e5d3: the route lands → 14, else 12.
    /// </summary>
    public static AdvAction CursorAction(AdvAction a, bool heroInBoat, bool routeLands = true) => a switch
    {
        AdvAction.Use when heroInBoat => AdvAction.UnboardShip,
        AdvAction.Interact when heroInBoat => routeLands ? AdvAction.UnboardShip : AdvAction.ShipMove,
        _ => a,
    };

    /// <summary>
    /// Cursor per action (0059e1f0 switch, jump table 0059e694/0059e6bc; day families via 0058c500).
    /// </summary>
    public static AdvCursor CursorFor(AdvAction a) => a switch
    {
        AdvAction.Move => AdvCursor.Move,
        AdvAction.ShipMove => AdvCursor.ShipMove,
        AdvAction.BoardShip => AdvCursor.BoardShip,
        AdvAction.UnboardShip => AdvCursor.UnboardShip,
        AdvAction.Use or AdvAction.Interact => AdvCursor.Use, // 0058c500 cases 5 and 6 share the USE tables
        AdvAction.Attack => AdvCursor.Attack,
        AdvAction.OwnBuilding => AdvCursor.Garrison,
        AdvAction.OwnTown => AdvCursor.Town,
        AdvAction.MeetHero => AdvCursor.MeetHeroes,
        AdvAction.SelfHero => AdvCursor.Finger,
        AdvAction.Wait => AdvCursor.Wait,
        AdvAction.Cast => AdvCursor.Cast,
        AdvAction.Default => AdvCursor.Default,
        _ => AdvCursor.CantGo, // NoPath (4), NoHero (8)
    };

    /// <summary>Generic map click with a hero selected: first click plots the route, the same pick again moves.</summary>
    void ClickTarget(HeroState hero, Tile tile, Vector2 screen)
    {
        var target = HoverTarget(screen, tile);
        var pick = (tile, target.Object, target.Hero);
        if (_plotted is { } dest && _plotPick == pick) { SendMove(hero, dest); _plotPick = null; return; }
        if (Verbose) GD.Print($"[H5] click {tile}: {target.Action} → {target.Dest} (object {target.Object}, {target.Days + 1} day(s))");
        if (target.Path == null || target.Action is AdvAction.NoPath or AdvAction.NoHero or AdvAction.SelfHero)
        {
            World.ClearPath();
            _plotted = null;
            _plotPick = null;
            ClearWalkPath(hero);
            return;
        }
        Plot(hero, target.Dest);
        _plotPick = _plotted != null ? pick : null;
    }

    /// <summary>Dev/test (`--adventure-hover=Kind[:body]`): points the fake mouse at the entrance (or the body
    /// cell farthest from it) of the object of that kind nearest to the selected hero; `SelectedHero` at that hero's model.</summary>
    public static string? DevHover;
    int _devHoverFrames;
    string? _devHoverLine;

    void DevHoverStep()
    {
        if (DevHover is not { } spec || Selected is not { } hero) return;
        var parts = spec.Split(':');
        if (parts[0] == "SelectedHero")
        {
            // `--adventure-hover=SelectedHero`: the fake mouse on the selected hero's model (above its tile centre).
            if (_devHoverFrames++ < 240) World.Camera.CenterOn(hero.Pos);
            if (World.HeroNode(hero.Id) is { } hn) FakeMouse = World.Camera.UnprojectPosition(hn.GlobalPosition + new Vector3(0, 2.8f, 0));
            if (Verbose && FakeMouse is { } fm && TileAt(fm) is { } ht)
            {
                var target = HoverTarget(fm, ht);
                var line = $"[H5] dev hover hero tile {ht}: {target.Action} → {target.Dest}, object {target.Object}, hero {target.Hero}, cursor {AdvCursors.Current}";
                if (line != _devHoverLine) GD.Print(_devHoverLine = line);
            }
            return;
        }
        if (parts[0] == "Caravan")
        {
            // `--adventure-hover=Caravan`: the fake mouse on the first caravan's tile (its tooltip, 00ce5d80).
            if (Session.S.Caravans.FirstOrDefault() is not { } caravan) return;
            if (_devHoverFrames++ < 240) World.Camera.CenterOn(caravan.Pos);
            FakeMouse = World.Camera.UnprojectPosition(World.TileCenter(caravan.Pos));
            return;
        }
        if (!Enum.TryParse<ObjectKind>(parts[0], true, out var kind)) return;
        var o = Session.Map.Objects
            .Where(x => x.Kind == kind && x.Pos.Floor == hero.Pos.Floor && x.ActiveTiles.Any()
                && !(Session.S.Objects.TryGetValue(x.Index, out var os) && os.Removed))
            .OrderBy(x => Math.Abs(x.Pos.X - hero.Pos.X) + Math.Abs(x.Pos.Y - hero.Pos.Y)).FirstOrDefault();
        if (o == null) return;
        var entrance = o.ActiveTiles.First();
        var tile = parts.Length > 1 && parts[1] == "body"
            ? o.BlockedTiles.Where(b => !o.ActiveTiles.Contains(b))
                .OrderByDescending(b => (b.X - entrance.X) * (b.X - entrance.X) + (b.Y - entrance.Y) * (b.Y - entrance.Y)).FirstOrDefault(entrance)
            : entrance;
        // Keep the camera on the object while the map settles (the start-up camera placement comes later).
        if (_devHoverFrames++ < 240) World.Camera.CenterOn(o.Pos);
        if (_devHoverFrames == 1) GD.Print($"[H5] dev hover {kind} #{o.Index} at {o.Pos}: pointing at {tile} (entrance {entrance})");
        FakeMouse = World.Camera.UnprojectPosition(World.TileCenter(tile));
        if (_devHoverFrames == 300 && parts.Contains("click") && TileAt(FakeMouse.Value) is { } ct)
            AdvClick(ct, false, FakeMouse.Value);
        if (Verbose && TileAt(FakeMouse.Value) is { } t)
        {
            var target = HoverTarget(FakeMouse.Value, t);
            var line = $"[H5] dev hover tile {t}: {target.Action} → {target.Dest}, object {target.Object}, hero {target.Hero}, cursor {AdvCursors.Current}";
            if (line != _devHoverLine) GD.Print(_devHoverLine = line);
        }
    }

    /// <summary>An object's own message (shared descriptor messagesFileRef[<paramref name="msg"/>]), or "".</summary>
    string ObjectMessage(int index, int msg, params (string Name, object Value)[] values)
    {
        if (index < 0 || index >= Session.Map.Objects.Count) return "";
        var m = Session.Map.Objects[index].Shared.Messages;
        return msg < m.Count && m[msg].Length > 0 ? AdvTexts.Get(m[msg].TrimStart('/'), values) : "";
    }

    /// <summary>Visit outcomes whose text the object's data defines (shrines, keymaster tents, border guards).</summary>
    string VisitMessage(ObjectVisited ov)
    {
        string Spell() => Session.S.Objects.TryGetValue(ov.Object, out var os) && os.SpellId is { } sp ? Game.Instance.Db.Spell(sp)?.Name ?? sp : "";
        return ov.What switch
        {
            // 00a80ed0: the learn and the known spell open no box (flying texts, AdventureScreen); a rune (00a345b0)
            // takes the RPGRoot RUNE_REQUIRE_* texts in place of messagesFileRef[4] / [5], with the same values.
            "shrine:cant" => ShrineRune(ov.Object)
                ? RpgWith("RUNE_REQUIRE_SKILL_LEVEL", ("spell", Spell()), ("skill", ShrineSkill(ov.Object)))
                : ObjectMessage(ov.Object, 4, ("spell", Spell()), ("skill", ShrineSkill(ov.Object))),
            // The hero is below the spell's level → messagesFileRef[5] (SpellCantBeLearned2) with spell / level.
            "shrine:level" => ShrineRune(ov.Object)
                ? RpgWith("RUNE_REQUIRE_HERO_LEVEL", ("spell", Spell()), ("level", ShrineLevel(ov.Object)))
                : ObjectMessage(ov.Object, 5, ("spell", Spell()), ("level", ShrineLevel(ov.Object))),
            "bank:empty" => ObjectMessage(ov.Object, 3),
            "prison:empty" => ObjectMessage(ov.Object, 2),
            "prison:full" => ObjectMessage(ov.Object, 3),
            _ when ov.What.StartsWith("msg:") && int.TryParse(ov.What[4..], out int n) => ObjectMessage(ov.Object, n),
            _ when ov.What.StartsWith("key:") => ObjectMessage(ov.Object, 2),
            _ when ov.What.StartsWith("key_again:") => ObjectMessage(ov.Object, 3),
            _ => "",
        };
    }

    /// <summary>The magic school skill a shrine's spell needs (the rule in Adventure.LearnSpell).</summary>
    int ShrineLevel(int index) =>
        Session.S.Objects.TryGetValue(index, out var so) && so.SpellId is { } ss ? Game.Instance.Db.Spell(ss)?.RequiredHeroLevel ?? 0 : 0;

    /// <summary>00a345b0 on the shrine's spell: a rune.</summary>
    internal bool ShrineRune(int index) =>
        Session.S.Objects.TryGetValue(index, out var os) && os.SpellId is { } sp && Game.Instance.Db.Spell(sp)?.School == "MAGIC_SCHOOL_RUNIC";

    static string RpgWith(string id, params (string Name, object Value)[] values) =>
        AdvTexts.RpgPath(id) is { Length: > 0 } path ? AdvTexts.Get(path.TrimStart('/'), values) : "";

    string ShrineSkill(int index)
    {
        if (!Session.S.Objects.TryGetValue(index, out var os) || os.SpellId is not { } sp || Game.Instance.Db.Spell(sp) is not { } def) return "";
        string? skill = def.School switch
        {
            "MAGIC_SCHOOL_DESTRUCTIVE" => "HERO_SKILL_DESTRUCTIVE_MAGIC",
            "MAGIC_SCHOOL_DARK" => "HERO_SKILL_DARK_MAGIC",
            "MAGIC_SCHOOL_LIGHT" => "HERO_SKILL_LIGHT_MAGIC",
            "MAGIC_SCHOOL_SUMMONING" => "HERO_SKILL_SUMMONING_MAGIC",
            _ => null,
        };
        return skill != null && Game.Instance.Db.Skills.TryGetValue(skill, out var sd) ? sd.Name ?? skill : "";
    }
}
