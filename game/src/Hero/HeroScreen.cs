using Godot;
using H5.Adventure.Engine;
using H5.Core.Data;
using H5.Core.Xdb;
using H5Reborn.Adventure;
using H5Reborn.Render;
using H5Reborn.Town;
using H5Reborn.Ui;
using HeroState = H5.Adventure.State.HeroState;

namespace H5Reborn.Hero;

/// <summary>
/// The hero screen (UI/HeroScreen3) over the 3D stand: the hero's adventure character in the UIGameRoot interface
/// map of the hero's tile or town (006c5190 / 006c7030, <see cref="Add3DStand"/>). Per H5_Game.exe 006ca4e0 / 006c8330 / 006c2710: single mode shows HeroPage_Self,
/// Bookmarks_HeroSingle and the Back_Single backdrop; meeting mode (two own heroes meet on the map) shows
/// HeroPage_Self2 (visiting hero, left), HeroPage_Meet (met hero, right), Bookmarks_HeroMeet only and the
/// Back_Meet backdrop. The backdrop's Layer1..Layer5 and both heroes' pages follow one page index (Army,
/// Inventory, Skills, Abilities, Biography). Creature stacks drag between the two armies; artifacts drag
/// between the paper dolls and backpacks of both heroes (HeroScreen.Artifacts.cs).
/// Bookmarks switch the Army (attributes, stacks with drag-and-drop/split, war machines), Inventory (paper
/// doll and the two-row backpack; drag or double click to wear/take off), Skills, Abilities and Biography pages of their
/// panel. Esc or right click closes it.
/// </summary>
public partial class HeroScreen : Control
{
    static readonly string[] Pages = { "Army", "Inventory", "Skills", "Abilities", "Biography" };

    /// <summary>One hero's page in the screen (one in single mode, two when heroes meet).</summary>
    sealed class Panel(HeroState hero, UiNode page, string bookmarks)
    {
        public HeroState Hero = hero;
        public readonly UiNode Page = page;
        public readonly string Bookmarks = bookmarks;
        /// <summary>The backpack rows' first shown columns (page +0x34 / +0x38).</summary>
        public readonly int[] Scroll = new int[2];
        public Panel? Other;
    }

    readonly AdventureScreen _adv;
    readonly TownScreen? _town;
    readonly HeroState _hero;
    readonly HeroState? _meet;
    UiScreen _ui = null!;
    UiNode? _backdrop;
    ArmySlots _army = null!;
    readonly List<Panel> _panels = new();

    public HeroScreen(AdventureScreen adv, HeroState hero, TownScreen? town = null, HeroState? meet = null)
    {
        _adv = adv;
        _hero = hero;
        _town = town;
        _meet = meet;
        Name = "HeroScreen";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
    }

    /// <summary>Opens the screen over the adventure map (double-click on an own hero).</summary>
    public static HeroScreen Open(AdventureScreen adv, HeroState hero)
    {
        var s = new HeroScreen(adv, hero);
        adv.DialogLayer.AddChild(s);
        return s;
    }

    /// <summary>
    /// The tavern's hero info (00636c30 case 4: the page's hero object +0x24 / +0x28, its vf 0x138, then 006c44f0 →
    /// the hero screen factory 006cc450 / 006cd9b0). The exe's offer is a hero object already holding its army; ours is
    /// built on a copy of the game (<see cref="H5.Adventure.Engine.Adventure.TavernHeroPreview"/>), so the screen shows
    /// that snapshot and its army and sends no commands. It opens over <paramref name="host"/> and closes back to it.
    /// </summary>
    /// <remarks>
    /// The two offers ride along (00636c95 passes +0x24 / +0x28 as the screen's +0x774 / +0x778): a hero that is not in
    /// its player's hero list puts the screen in mode 1 (006cb700, +0x7dc), where previous / next (006c4a80 / 006c49c0
    /// → 006c2550 / 006c25b0) open offer 1 / offer 2 when it exists and is not the hero shown (006c4880 reopens with the
    /// same pair); 006c5380 enables the buttons on the same test.
    /// </remarks>
    public static HeroScreen OpenPreview(AdventureScreen adv, HeroState hero, TownScreen town, Control host,
        string? offer1 = null, string? offer2 = null, Func<string, HeroState>? build = null, string? shown = null, string? startPage = null)
    {
        var s = new HeroScreen(adv, hero, town)
        {
            _preview = true, _previewOffers = (offer1, offer2), _previewBuild = build, _previewShown = shown, _startPage = startPage,
        };
        host.AddChild(s);
        return s;
    }

    /// <summary>A hero that is not in the game state (a tavern offer): shown read-only, armies from the snapshot.</summary>
    bool _preview;
    (string? Prev, string? Next) _previewOffers;
    Func<string, HeroState>? _previewBuild;
    string? _previewShown;

    /// <summary>Opens the meeting screen for two heroes of the same player standing next to each other.</summary>
    public static HeroScreen OpenMeeting(AdventureScreen adv, HeroState visitor, HeroState met)
    {
        var s = new HeroScreen(adv, visitor, meet: met);
        adv.DialogLayer.AddChild(s);
        return s;
    }

    public override void _Ready()
    {
        Add3DStand();
        _ui = new UiScreen("UI/HeroScreen3.(WindowScreen).xdb");
        AddChild(_ui);
        // 006ca4e0: the meeting keeps only Bookmarks_HeroMeet, the single screen only Bookmarks_HeroSingle.
        _ui.SetVisible("Bookmarks_HeroSingle", _meet == null);
        _ui.SetVisible("Bookmarks_HeroMeet", _meet != null);
        // 006c8330: the backdrop is Back_Meet in a meeting, else Back_Single (Back_Single2 belongs to the
        // screen's +0x720 mode, not traced); its Layer1..Layer5 are the five pages' backgrounds.
        _backdrop = _ui.Find(_meet != null ? "Back_Meet" : "Back_Single");
        foreach (var bg in new[] { "Back_Meet", "Back_Single", "Back_Single2" }) _ui.SetVisible(bg, false);
        if (_backdrop != null) _backdrop.Visible = true;
        _ui.SetVisible("HeroPage_Self", _meet == null);
        _ui.SetVisible("HeroPage_Self2", _meet != null);
        _ui.SetVisible("HeroPage_Meet", _meet != null);
        if (_meet == null)
            _panels.Add(new Panel(_hero, _ui.Find("HeroPage_Self")!, "Bookmarks_HeroSingle"));
        else
        {
            var left = new Panel(_hero, _ui.Find("HeroPage_Self2")!, "Bookmarks_HeroMeet");
            var right = new Panel(_meet, _ui.Find("HeroPage_Meet")!, "Bookmarks_HeroMeet");
            (left.Other, right.Other) = (right, left);
            _panels.Add(left);
            _panels.Add(right);
        }
        foreach (var p in _panels) p.Page.Visible = true;
        _ui.Bus.On("bookmark", (_, src) =>
        {
            var name = src?.Name.ToString() ?? "Army";
            var group = src?.GetParent()?.Name.ToString() ?? "Bookmarks_HeroSingle";
            if (_panels.Any(p => p.Bookmarks == group)) ShowPageByName(name == "Invertory" ? "Inventory" : name);
        });
        _ui.Bus.On("cast_spell", OpenSpellbook);
        SetUpArtifacts();

        // One ArmySlots for both panels so stacks drag between the two heroes (TransferStackCmd /
        // SwapStacksCmd accept a neighbouring own hero as the target).
        _army = new ArmySlots(this, () => cmd => Apply(cmd))
        {
            ReadOnly = _preview,
            // 006bd5b0: the screen's player (+0x2c) against the hero's owner.
            IsForeignHero = id => _adv.Session.S.Hero(id) is { } fh && fh.Owner != _adv.Session.Human.Index,
            InfoRules = v => InfoRules(v.Hero),
            UpgradeTown = v => UpgradeTown(v.Hero),
            Engine = () => _adv.Session.Game,
        };
        _army.Changed += Refresh;
        foreach (var p in _panels)
            for (int i = 1; i <= 7; i++)
                if (Find(p, $"Army/ArmyStacks/Slot_{i}") is { } slot)
                    _army.Add(new ArmySlotView { Node = slot, Hero = p.Hero.Id, Slot = i - 1, Snapshot = _preview ? p.Hero : null });
        // Meeting: clicking a war machine sends that slot to the other hero (CSwapWarMachinesCmd exchanges the slot).
        if (_meet != null)
            foreach (var p in _panels)
                foreach (var (window, machine) in new[] { ("Ballista", "WAR_MACHINE_BALLISTA"), ("FirstAidTent", "WAR_MACHINE_FIRST_AID_TENT"), ("AmmoCart", "WAR_MACHINE_AMMO_CART") })
                    if (Find(p, $"Army/WarMachinesStacks/{window}") is { } wm)
                    {
                        var panel = p;
                        wm.MouseFilter = MouseFilterEnum.Stop;
                        wm.GuiInput += ev =>
                        {
                            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && panel.Other is { } other)
                                Apply(new SwapWarMachinesCmd(panel.Hero.Id, other.Hero.Id, machine));
                        };
                    }
        ShowPageByName("Army");
        // Dev (screenshots): `--hero-page=Inventory|Skills|Abilities|Biography` opens that bookmark.
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--hero-page=")) is { } pg) ShowPageByName(pg["--hero-page=".Length..]);
        if (_startPage != null) ShowPageByName(_startPage);
        if (_mentor) SetUpMentor();
        else SetUpJogDial();
        // Dev (screenshots): `--hero-dev=msg;msg;...` sends each message 0.8 s apart: "info:<m>" to the last creature
        // info screen's bus, "cast" opens the spell book, "rhold:skill[:N]" / "rhold:art" holds the right button on the
        // Nth skill window / the first filled artifact window (clicking tooltip screenshots; with `--hero-page=`), anything else
        // goes to this screen's bus (e.g. jd_button_4_reaction).
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--hero-dev=")) is { } dev)
        {
            double t = 1.0;
            foreach (var m in dev["--hero-dev=".Length..].Split(';'))
            {
                var msg = m;
                GetTree().CreateTimer(t).Timeout += () =>
                {
                    if (msg == "cast") OpenSpellbook();
                    else if (msg.StartsWith("info:")) Interaction.CreatureInfoWindow.Last?.Bus.Send(msg[5..]);
                    else if (msg.StartsWith("rhold:")) DevRightHold(msg[6..]);
                    else DevSend(msg);
                };
                t += 0.8;
            }
        }
    }

    void Add3DStand()
    {
        // 006ca4e0: only the single-hero modes (006c05e0: +0x7dc 0 or 5) build the stand scene (006c72e0). The others
        // — the meeting — have none: the screen below stays drawn and is darkened by the partial fade (00795450,
        // vf 0x1c = 00795380(duration, from 1.0, to dark value); 007953a0 goes linearly from 1 to the dark value and
        // 00795490 draws the whole screen with that grey): partial_fade_dark_value 0.5 in partial_fade_duration 0.1 s.
        if (_meet != null)
        {
            var fade = new ColorRect { Name = "PartialFade", Color = new Color(0, 0, 0, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
            AddChild(fade);
            fade.CreateTween().TweenProperty(fade, "color:a", 1f - 0.5f, 0.1);
            return;
        }
        // 006cb700: a hero that is not in its player's hero list (a tavern offer) puts the screen in mode 1, which builds
        // no stand either (006ca5b9: the N_HERO_SCREEN3_ID 3D screen over an empty scene).
        if (_preview) return;
        // 006cb700 (modes 0 / 5) picks the screen's interface map with 006c5190 (kept at +0x7a8, resolved +0x7c8).
        var mapPath = InterfaceMapPath();
        if (mapPath == null || !Game.Instance.Fs.Exists(mapPath)) return;
        var vpc = new SubViewportContainer { Name = "Hero3D", AnchorRight = 1, AnchorBottom = 1, Stretch = true, MouseFilter = MouseFilterEnum.Ignore };
        var vp = new SubViewport { OwnWorld3D = true, HandleInputLocally = false };
        vpc.AddChild(vp);
        AddChild(vpc);
        // 006c7030 → 0081e700 → 0081e2e0: the interface map's world (the small special arena: its terrain, objects and
        // ambient light), in which the object named "herotoremove" (floor 0, then 1) is replaced (00434bf0 command) by
        // the hero's adventure model (008bae00) playing its AnimSet (00680240 → 00453980 / 008b95e0) at the centre of
        // the placeholder's tile on the terrain (00420480: 2x + 1, 2y + 1, height 00420360).
        var def = Arena.ArenaDefinition.FromScenery(mapPath, 0, 0, Arena.ArenaGrid.Width, Arena.ArenaGrid.Height);
        var spot = def.Statics.FirstOrDefault(st => st.Name == "herotoremove");
        if (spot != null) def.Statics.Remove(spot);
        var arena = Arena.ArenaScene.Create(def);
        vp.AddChild(arena);
        H5Reborn.Adventure.Water.SeaReflection.Suspend(true);
        arena.TreeExiting += () => H5Reborn.Adventure.Water.SeaReflection.Suspend(false);
        // Not part of this view: the combat grid, combat camera and the occluder fade of a battlefield.
        arena.Overlay.Visible = false;
        arena.Camera.Current = false;
        float sx = (spot?.X ?? 0) + 0.5f, sy = (spot?.Y ?? 0) + 0.5f;
        // 006c7030: the placed position is the camera offset (0066f260 returns 1), the zero vector without a placeholder.
        var offset = spot == null ? System.Numerics.Vector3.Zero
            : new System.Numerics.Vector3(sx * Arena.ArenaGrid.TileSize, sy * Arena.ArenaGrid.TileSize, def.Terrain.SampleHeight(sx, sy));
        if (arena.GetNodeOrNull<Node3D>("SkyDome") is { } dome) dome.Position = ModelBuilder.ToGodot(offset) with { Y = 0 };
        var cam = new Camera3D { Name = "HeroCamera", Near = 1, Far = 1000 };
        arena.AddChild(cam);
        Callable.From(() =>
        {
            ResetFades(arena);
            cam.MakeCurrent();
            Game.Instance.Heroes.TryGetValue(_hero.DefId, out var def0);
            var root = def0 != null && Game.Instance.Fs.Exists(def0.SourcePath) ? Game.Instance.Xdb.Load(def0.SourcePath).Root : null;
            // 006c72e0: the camera record is the hero's HeroIndividualCamera (shared +0x154, reader 00a0c3b0), else the
            // class camera of UIGameRoot (007c5100 over the hero's class, vf 0x258). 007ce030 reads only Pos (+0x4c), Rot
            // x / y (+0x58), Rod (+0x64) and FOV (+0x68): Pos is the eye, looking along qZ(Rot y)·qX(Rot x)·(+Y); near 1 /
            // far 1000 are 006c72e0's constants. The anchor's turn about Z by 00e0be18 is 0.0; then the offset is added.
            var camHref = (string?)root?.Element("HeroIndividualCamera")?.Attribute("href");
            var camPath = !string.IsNullOrEmpty(camHref) ? XdbRef.Parse(camHref, def0!.SourcePath).Path : UiGameRoot.HeroScreenCamera(_hero.Class);
            if (camPath != null && Game.Instance.Fs.Exists(camPath) && Game.Instance.Xdb.Load(camPath).Root is { } rec)
            {
                float F(string a, string b) => XmlHelpers.FloatValue(rec.Element(a)?.Element(b), 0);
                float pitch = Mathf.DegToRad(F("Rot", "x")), yaw = Mathf.DegToRad(F("Rot", "y"));
                var eye = new System.Numerics.Vector3(F("Pos", "x"), F("Pos", "y"), F("Pos", "z")) + offset;
                var fwd = ModelBuilder.ToGodot(new System.Numerics.Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(pitch)));
                cam.GlobalTransform = new Transform3D(Basis.LookingAt(fwd, Mathf.Abs(fwd.Y) > 0.999f ? Vector3.Forward : Vector3.Up), ModelBuilder.ToGodot(eye));
                float fov = XmlHelpers.FloatValue(rec.Element("FOV"), 35f);
                void Project() => TownScene3D.HeroScreenProjection(cam, fov, vp.Size);
                Project();
                vp.SizeChanged += Project;
            }
            if (root == null || spot == null) return;
            var href = (string?)root.Element("HeroCharacterAdventure")?.Attribute("href");
            if (string.IsNullOrEmpty(href)) return;
            try
            {
                // The adventure visual: the owner's ColourModels variant, as AdvWorld.BuildHero.
                var charPath = XdbRef.Parse(href, def0!.SourcePath).Path;
                if (!Game.Instance.Fs.Exists(charPath) || Game.Instance.Xdb.Load(charPath).Root is not { } character) return;
                var colour = _adv.Session.S.Players.FirstOrDefault(p => p.Index == _hero.Owner)?.Colour ?? "";
                var (model, set) = AdvWorld.HeroVisual(character, charPath, colour);
                if (model == null) return;
                var c = CharacterBuilder.BuildFromModel(model, set, System.IO.Path.GetFileNameWithoutExtension(charPath));
                // 00453980 gets the position only: the model keeps rotation 0.
                c.Position = ModelBuilder.ToGodot(offset);
                arena.AddChild(c);
            }
            catch (Exception e) { GD.PushWarning($"[H5] hero stand: {e.Message}"); }
        }).CallDeferred();
    }

    /// <summary>
    /// 006c5190: the hero's adventure-map object (+0x1a4 vf 0x100) → the tile type of its tile (passability tile +0,
    /// 00bcc310 on vf 0x160) → UIGameRoot byTileMaps (0081e1e0); a hero with no map object in a town (vf 0x54, a
    /// garrison) → the town's type (vf 0xd4) → byTownMaps (0081e160). The third case (vf 0 → vf 0x8c) is not traced:
    /// no map (no stand).
    /// </summary>
    string? InterfaceMapPath()
    {
        if (_hero.Garrisoned && _hero.InTown >= 0)
            return _adv.Session.S.Town(_hero.InTown) is { } town ? UiGameRoot.InterfaceMap(true, town.Type) : null;
        var f = _adv.Session.Map.Floor(_hero.Pos.Floor);
        if (f == null || _hero.Pos.X < 0 || _hero.Pos.Y < 0 || _hero.Pos.X >= f.Width || _hero.Pos.Y >= f.Height || f.Ground.Length == 0) return null;
        int g = f.Ground[_hero.Pos.Y * f.Width + _hero.Pos.X];
        return UiGameRoot.InterfaceMap(false, g < H5.Adventure.Map.TerrainPassability.TypeNames.Length ? H5.Adventure.Map.TerrainPassability.TypeNames[g] : "");
    }

    static void ResetFades(Node root)
    {
        foreach (var child in root.GetChildren())
        {
            if (child is GeometryInstance3D g) g.Transparency = 0;
            ResetFades(child);
        }
    }

    static UiNode? Find(Panel p, string path) => p.Page.FindChild(path.Split('/')[0], true, false) is UiNode first
        ? path.Contains('/') ? first.GetNodeOrNullByNames(path.Split('/')[1..]) : first
        : null;

    bool Apply(AdvCommand cmd)
    {
        if (_preview) return false;
        var r = _adv.Session.Apply(cmd);
        if (!r.Ok) GD.Print($"[H5] hero screen: {cmd.GetType().Name} rejected: {r.Error}");
        Refresh();
        _town?.Refresh();
        return r.Ok;
    }

    void ShowPage(Panel panel, string page)
    {
        // 006c2710: backdrop layer i shows while the page index is i (Layer1 Army … Layer5 Biography).
        if (_backdrop != null)
            for (int i = 0; i < Pages.Length; i++)
                if (_backdrop.FindChild($"Layer{i + 1}", true, false) is UiNode layer) layer.Visible = Pages[i] == page;
        foreach (var p in Pages) if (panel.Page.FindChild(p, false, false) is UiNode n) n.Visible = p == page;
        // The page-level attribute panel replaces the face/name block on the Inventory page (the Army
        // page shows attributes inside its own panel).
        if (panel.Page.FindChild("Attributes", false, false) is UiNode top) top.Visible = page == "Inventory";
        if (panel.Page.FindChild("HeroInfo", false, false) is UiNode info) info.Visible = page != "Inventory";
        // 006c2710: bookmark i (screen +0x4c8) is set to state 0 while page i is shown, else to state 1 (vf 0xc(!shown)).
        // The data agrees: state 0 is the Active picture with no commands, state 1 the Passive one whose
        // CommandsOnEnterState send "bookmark"; AutoChangeState is false, so a click runs the current state's
        // commands — only a bookmark of a page not shown switches.
        foreach (var bm in new[] { "Army", "Invertory", "Skills", "Abilities", "Biography" })
            if (_ui.Find($"{panel.Bookmarks}/{bm}") is { } b && b.Window.ButtonStates.Count > 1)
                b.SetState(BookmarkState(bm, page));
        Refresh();
    }

    /// <summary>The state of a page's bookmark button (006c2710): 0 on the page shown, 1 elsewhere.</summary>
    internal static int BookmarkState(string bookmark, string page) => (bookmark == "Invertory" ? "Inventory" : bookmark) == page ? 0 : 1;

    public void Refresh()
    {
        if (_adv.Session.S.Players.FirstOrDefault(p => p.Index == _hero.Owner) is { } owner) TownUi.SetResourceBar(_ui, owner);
        _army.Refresh(_adv.Session.S);
        foreach (var p in _panels)
        {
            if (!_preview && _adv.Session.S.Hero(p.Hero.Id) is { } fresh) p.Hero = fresh;
            RefreshPanel(p);
        }
    }

    void RefreshPanel(Panel panel)
    {
        var h = panel.Hero;
        var db = Game.Instance.Db;
        TownUi.SetPicture(Find(panel, "HeroInfo/Face"), TownUi.HeroFace(h));
        var name = Find(panel, "HeroInfo/Name");
        name?.SetValue("HeroName", h.Name);
        name?.SetValue("HeroLevel", h.Level.ToString());
        name?.SetValue("HeroClass", ClassName(h.Class));
        // 006bed90: the bar shows (exp − T(level)) / (T(level + 1) − T(level)); its tooltip (ExpTooltip.txt) gets
        // current = exp and next = T(level + 1).
        long cur = Game.Instance.Db.Experience.For(h.Level), next = Game.Instance.Db.Experience.For(h.Level + 1);
        if (Find(panel, "HeroInfo/Experience") is { } bar)
        {
            SetProgress(bar, next > cur ? (float)(h.Experience - cur) / (next - cur) : 0f);
            var tip = bar.Window.TooltipPath is { } tp ? UiResources.Instance.Text(tp) : null;
            bar.TooltipText = string.IsNullOrEmpty(tip) ? $"{h.Experience}/{next}"
                : UiResources.StripMarkup(tip.Replace("<value=current>", h.Experience.ToString()).Replace("<value=next>", next.ToString()));
        }

        // 006c3220 → 006be820 over the record 00666b50 copies from the hero's tooltip info (00b584f0 / 00b582c0): the values
        // are hero vf 0x10 / 0x14 / 0x18 / 0x1c / 0xc / 8 (worn artifacts, the kingdom's buildings), each coloured by
        // 006be780 against the bases of vf 0x23c (00b4c190): Attribute_red below, Attribute_green above, else Attribute.
        var g = _adv.Session.Game;
        var bases = H5.Adventure.Engine.Adventure.HeroStatBases(h);
        foreach (var attrs in panel.Page.FindChildren("Attributes", "", true, false).OfType<UiNode>())
        {
            Set(attrs, "Attack", g.HeroAttack(h), bases.Attack);
            Set(attrs, "Defence", g.HeroDefence(h), bases.Defence);
            Set(attrs, "SpellPower", g.HeroSpellPower(h), bases.SpellPower);
            Set(attrs, "Knowledge", g.HeroKnowledge(h), bases.Knowledge);
            Set(attrs, "Morale", g.HeroMoraleStat(h), bases.Morale);
            Set(attrs, "Luck", g.HeroLuckStat(h), bases.Luck);
            if (attrs.FindChild("Mana", true, false) is UiNode mana)
            {
                mana.SetValue("Attribute", h.Mana.ToString());
                mana.SetValue("AttributeMax", _adv.Session.Game.MaxMana(h).ToString());
            }
        }

        foreach (var (window, has, machine) in new[] { ("Ballista", h.Ballista, "WAR_MACHINE_BALLISTA"), ("FirstAidTent", h.FirstAidTent, "WAR_MACHINE_FIRST_AID_TENT"), ("AmmoCart", h.AmmoCart, "WAR_MACHINE_AMMO_CART") })
            if (Find(panel, $"Army/WarMachinesStacks/{window}") is { } wm)
                TownUi.SetPicture(wm.FindChild("Pic", true, false) as Control, has ? TownUi.CreatureIcon(machine) : null);

        // Paper doll and backpack.
        RefreshArtifacts(panel);

        FillSkillsTable(panel, h);
        // Abilities (006c3790 over the rows 006c9f30 collected: Abilities0, 1, … and in each the windows Perk0, 1, … until a
        // name is missing; stock: 5 rows of 3, MMH 5.5: 7 rows). The rows are the hero's skills (vf 0x17c = 00b4f020: the
        // SKILLTYPE_SKILL entries of the hero's list with a mastery, in list order) from the SECOND on — the first, the
        // class skill, has its perks in the Skills page's Racial row (006c74a0) — less any entry of skill type 3 (none
        // among skills). A row shows the skill at its mastery (vf 0x174) and the hero's perks of that skill (vf 0x180 =
        // 00b4f0d0: the list's entries whose basic skill it is, in list order) whose mastery (vf 0x174) is positive;
        // rows and perk windows past the end are hidden.
        int Eff(string id) => ListMastery(h, id);
        var perkDefs = _adv.Session.Db.Perks;
        var rows = AbilityRows(h.Skills.Where(s => s.Mastery > Mastery.None).Select(s => s.SkillId).ToList(), h.Perks,
            p => perkDefs.TryGetValue(p, out var pd) ? pd.BasicSkill : null, Eff);
        for (int row = 0; Find(panel, $"Abilities/Abilities{row}") is { } line; row++)
        {
            line.Visible = line.Window.Visible = row < rows.Count;
            if (row >= rows.Count)
            {
                foreach (var w in line.GetChildren().OfType<UiNode>()) _skillTips.Remove(w);
                continue;
            }
            var (skill, perks) = rows[row];
            // 006c3680 (the row's skill and each perk): shown, the Icon child gets the skill's picture at the given
            // mastery and the window the skill tooltip 00a33960(id, 0, hero), as the Racial row's windows.
            if (line.FindChild("Skill", false, false) is UiNode sw)
            {
                TownUi.SetPicture(sw.FindChild("Icon", false, false) as Control, AdvDialogs.SkillIcon(skill, Eff(skill)));
                SkillTip(sw, (skill, 0, h));
            }
            for (int k = 0; line.FindChild($"Perk{k}", false, false) is UiNode slot; k++)
            {
                bool shown = k < perks.Count;
                slot.Visible = slot.Window.Visible = shown;
                var host = slot.FindChild("Icon", false, false) as Control;
                TownUi.SetPicture(host, shown ? AdvDialogs.SkillIcon(perks[k], Eff(perks[k])) : null);
                if (shown) SkillTip(slot, (perks[k], 0, h));
                else _skillTips.Remove(slot);
            }
        }

        // Biography (006c1890): "biography" = the hero's text (vf 0x26c = 00b4d4d0, hero +0x78), set at creation (009aa5f0)
        // from the combined Editable's BiographyFileRef (+0x10): the shared hero's Editable, or the map hero's with
        // OverrideMask bit 2 (HeroState.Biography). The ref sits in <Editable>, not at the root (was read from the root:
        // the page showed no biography).
        if (Find(panel, "Biography") is { } bio && Game.Instance.Heroes.TryGetValue(h.DefId, out var hd) && Game.Instance.Fs.Exists(hd.SourcePath))
        {
            var root = Game.Instance.Xdb.Load(hd.SourcePath).Root!;
            var text = h.Biography ?? Game.Instance.Xdb.ReadText(
                (string?)root.Element("Editable")?.Element("BiographyFileRef")?.Attribute("href"), hd.SourcePath) ?? "";
            foreach (var tv in bio.FindChildren("*", "", true, false).OfType<UiNode>().Where(n => n.Window.Type == "WindowTextView"))
            {
                tv.SetValue("biography", text);
                tv.SetValue("spec_name", SpecializationName(h));
                tv.SetValue("spec_desc", hd.SpecializationDescription);
            }
        }
    }

    /// <summary>
    /// Hero vf 0x174 (00b4d150) over the hero's one list of skills and perks (+0x90): a skill reads its mastery
    /// (<see cref="H5.Adventure.Engine.Adventure.EffectiveMastery"/>), a perk's entry holds 1 (00b57ab0 stores 1 and
    /// only raises SKILLTYPE_SKILL entries). Ours keeps perks in their own list, so a perk read 0 here and the Racial
    /// row never showed one.
    /// </summary>
    internal static int ListMastery(HeroState h, string id) =>
        h.HasPerk(id) ? 1 : H5.Adventure.Engine.Adventure.EffectiveMastery(h, id);

    /// <summary>
    /// The Abilities page's rows (006c3790): each of the hero's skills after the first with the hero's perks of that
    /// skill whose mastery is positive, both in the order of the hero's list; a perk counts once (the exe's list holds
    /// one entry per id).
    /// </summary>
    internal static List<(string Skill, List<string> Perks)> AbilityRows(IReadOnlyList<string> skills, IReadOnlyList<string> perks,
        Func<string, string?> basicSkill, Func<string, int> mastery)
    {
        var rows = new List<(string, List<string>)>();
        for (int i = 1; i < skills.Count; i++)
            rows.Add((skills[i], perks.Where(p => basicSkill(p) == skills[i] && mastery(p) > 0).Distinct().ToList()));
        return rows;
    }

    /// <summary>
    /// Artifact slots (doll and backpack) carry a "Pic" child window that draws the empty slot; the artifact icon goes on
    /// it (drawn under it, the icon was hidden).
    /// </summary>
    static Control SlotPicture(UiNode slot) => slot.FindChild("Pic", false, false) as Control ?? slot;

    /// <summary>WindowProgressBar: its Forward texture (BackgroundSimpleScallingTexture) cropped to the fraction.</summary>
    internal static void SetProgress(UiNode bar, float fraction)
    {
        bar.SetMeta("progress", Math.Clamp(fraction, 0f, 1f));
        if (bar.GetNodeOrNull<Control>("_Fill") is not { } clip)
        {
            clip = new Control { Name = "_Fill", ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
            clip.AddChild(new TextureRect
            {
                Texture = ProgressTexture(bar), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
            });
            bar.AddChild(clip);
            bar.Resized += () => LayoutProgress(bar, clip);
        }
        LayoutProgress(bar, clip);
    }

    static void LayoutProgress(UiNode bar, Control clip)
    {
        float f = bar.HasMeta("progress") ? bar.GetMeta("progress").AsSingle() : 0f;
        ((TextureRect)clip.GetChild(0)).Size = bar.Size;
        clip.Size = new Vector2(bar.Size.X * f, bar.Size.Y);
    }

    static Texture2D? ProgressTexture(UiNode bar)
    {
        var fwd = (string?)bar.Window.RawShared?.Element("Forward")?.Attribute("href");
        var from = bar.Window.SharedPath ?? bar.Window.SourcePath;
        if (string.IsNullOrEmpty(fwd) || string.IsNullOrEmpty(from)) return null;
        var bg = XdbRef.Parse(fwd, from).Path;
        if (!Game.Instance.Fs.Exists(bg)) return null;
        var tex = (string?)Game.Instance.Xdb.Load(bg).Root?.Element("Texture")?.Attribute("href");
        return string.IsNullOrEmpty(tex) ? null : Game.Instance.LoadTexture(XdbRef.Parse(tex, bg).Path);
    }

    /// <summary>006be780: the values are cleared (00b298f0), then "Attribute" + "_red" (value &lt; base) / "_green" (value &gt; base) is set.</summary>
    static void Set(UiNode attrs, string name, int value, int @base)
    {
        if (attrs.FindChild(name, true, false) is not UiNode n) return;
        string key = value < @base ? "Attribute_red" : value > @base ? "Attribute_green" : "Attribute";
        foreach (var k in new[] { "Attribute", "Attribute_red", "Attribute_green" }) n.SetValue(k, k == key ? value.ToString() : "");
    }

    /// <summary>
    /// cast_spell = 006c1ee0: nothing with a second hero on the screen (+0x1b4, the meeting has its own
    /// cast_spell_meet 006c0790) or in mode 6; else 00688f90 with s3 / s4 / s5 = 1 / 1 / 0 (0 / 0 in the duel modes
    /// 3 / 5 / 6), the HUD's flags — the same book, Adventure tab, page kept, spells cast as from the map
    /// (<see cref="AdventureScreen.OpenSpellbookFor"/>).
    /// </summary>
    void OpenSpellbook()
    {
        if (_meet != null || _preview) return;
        var book = _adv.OpenSpellbookFor(_hero, this);
        book.Closed += Refresh;
        // The screen's ISelectSpellNotify (+0x17c, vtable 00e3581c) slot 0 = 006c2610: the pick goes on to the screen's
        // notify target (+0x1ac) or, without one, to the screen below it (008384d0 cast to ISelectSpellNotify: the
        // adventure screen, which casts), then the hero screen closes (006d0960, as its exit button), whatever the cast
        // did. Here the adventure screen's own Chosen handler (subscribed first) casts; this one then closes the screen.
        book.Chosen += _ => CloseHeroScreen();
    }

    internal static string ClassName(string cls)
    {
        const string table = "GameMechanics/RefTables/HeroClass.xdb";
        var item = Game.Instance.Xdb.Load(table).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == cls);
        var text = Game.Instance.Xdb.ReadText((string?)item?.Element("obj")?.Element("NameFileRef")?.Attribute("href"), table);
        return string.IsNullOrWhiteSpace(text)
            ? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(cls.Replace("HERO_CLASS_", "").Replace('_', ' ').ToLowerInvariant())
            : text.Trim();
    }

    internal static Texture2D? SpecializationIcon(HeroState h)
    {
        if (!Game.Instance.Heroes.TryGetValue(h.DefId, out var def) || !Game.Instance.Fs.Exists(def.SourcePath)) return null;
        var href = (string?)Game.Instance.Xdb.Load(def.SourcePath).Root?.Element("SpecializationIcon")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(XdbRef.Parse(href, def.SourcePath).Path);
    }

    internal static string SpecializationName(HeroState h) =>
        Game.Instance.Heroes.TryGetValue(h.DefId, out var def) ? def.SpecializationName : "";

    /// <summary>What each skills-table window shows now (its clicking tooltip reads it when the right button goes down).</summary>
    readonly Dictionary<Control, (string Id, int Level, HeroState Hero)> _skillTips = new();

    /// <summary>
    /// The skills table (006c7a70 binds Cell_1..6 with their Icon / Desc, Racial_1..5, Racial_Desc, table_selection and
    /// small_selection; 006c99e0 refills it through 006c74a0(table, hero, mode == 6)):
    /// cells = the hero's basic skills with a mastery, in the hero's list order (hero vf 0x17c = 00b4f020 over +0x90), at
    /// most six: Icon = the skill's icon at the mastery of vf 0x174 (00b4d150, the Pendant of Mastery's +1 included;
    /// 00876400), Desc = its name at that mastery (008755e0), the clicking tooltip SHeroSkillTooltip(skill, mastery, hero)
    /// (00a33960 → 006b7c80), shown; the cells left over are hidden (vf 0x44(0)). Racial_1 = the specialisation: Icon =
    /// hero vf 0x280, tooltip = an SObjCommonTooltip (00585cb0) with the name (vf 0x278) and description (vf 0x27c), shown.
    /// Racial_2..5 = the perks of the first listed skill (vf 0x180 = 00b4f0d0: the hero's perks of that skill, list
    /// order) with a mastery (vf 0x174 &gt; 0), each through 006c3680: shown, its icon, tooltip SHeroSkillTooltip(perk, 0,
    /// hero); the rest hidden. Racial_Desc is never written (its text string is Racial_Desc_Format, "&lt;body_bright&gt;").
    /// Mode 6 (a duel screen, not reachable here) also dims the icons of skills the hero cannot forget (006c06b0 /
    /// 006c0670: tint 0x4b) — not ported.
    /// </summary>
    void FillSkillsTable(Panel panel, HeroState h)
    {
        int Eff(string id) => ListMastery(h, id);
        var listed = h.Skills.Where(s => s.Mastery > Mastery.None).Select(s => s.SkillId).ToList();
        for (int i = 0; i < 6; i++)
        {
            if (Find(panel, $"Skills/Cell_{i + 1}") is not { } cell) continue;
            bool shown = i < listed.Count;
            cell.Visible = cell.Window.Visible = shown;
            if (!shown) { _skillTips.Remove(cell); continue; }
            int m = Eff(listed[i]);
            TownUi.SetPicture(cell.FindChild("Icon", true, false) as Control, AdvDialogs.SkillIcon(listed[i], m));
            (cell.FindChild("Desc", true, false) as UiNode)?.SetText($"<body_bright>{AdvDialogs.SkillName(listed[i], m)}");
            SkillTip(cell, (listed[i], m, h));
        }
        if (Find(panel, "Skills/Racial_1") is { } racial)
        {
            racial.Visible = racial.Window.Visible = true;
            TownUi.SetPicture(racial.FindChild("Icon", true, false) as Control, SpecializationIcon(h));
            if (!racial.HasMeta("h5_spec_tip"))
            {
                racial.SetMeta("h5_spec_tip", true);
                SpecTooltip(racial, () => panel.Hero);
            }
        }
        var perks = listed.Count == 0 ? new List<string>()
            : h.Perks.Where(p => _adv.Session.Db.Perks.TryGetValue(p, out var pd) && pd.BasicSkill == listed[0] && Eff(p) > 0).ToList();
        for (int k = 2; k <= 5; k++)
        {
            if (Find(panel, $"Skills/Racial_{k}") is not { } slot) continue;
            bool shown = k - 2 < perks.Count;
            slot.Visible = slot.Window.Visible = shown;
            if (!shown) { _skillTips.Remove(slot); continue; }
            TownUi.SetPicture(slot.FindChild("Icon", true, false) as Control, AdvDialogs.SkillIcon(perks[k - 2], Eff(perks[k - 2])));
            SkillTip(slot, (perks[k - 2], 0, h));
        }
    }

    void DevRightHold(string what)
    {
        var parts = what.Split(':');
        Control? node = parts[0] == "art" ? _artSlots.FirstOrDefault(s => ArtifactIn(s) != null)?.Node
            : _skillTips.Keys.Where(k => IsInstanceValid(k) && k.IsVisibleInTree()).ElementAtOrDefault(parts.Length > 1 ? int.Parse(parts[1]) : 0);
        GD.Print($"[H5] dev right hold {what}: {(node == null ? "none" : node.GetGlobalRect().ToString())}");
        node?.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = node.Size / 2 });
    }

    void SkillTip(Control node, (string Id, int Level, HeroState Hero) what)
    {
        bool first = !_skillTips.ContainsKey(node) && !node.HasMeta("h5_skill_tip");
        _skillTips[node] = what;
        if (!first) return;
        node.SetMeta("h5_skill_tip", true);
        HeroSkillTooltip.Attach(node, () => _skillTips.TryGetValue(node, out var w) ? w : ("", 0, what.Hero));
    }

    /// <summary>The specialisation's SObjCommonTooltip in the clicking tooltip creator (as <see cref="ArtifactTooltip"/>).</summary>
    void SpecTooltip(Control node, Func<HeroState> hero)
    {
        Control? shown = null;
        void Clear() { shown?.QueueFree(); shown = null; }
        node.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
            Clear();
            if (!mb.Pressed || !Game.Instance.Heroes.TryGetValue(hero().DefId, out var def)) return;
            const string Common = "UI/Tooltips/CommonAdvObjTooltip/";
            var title = (UiResources.Instance.Text(Common + "name.txt") ?? "").Replace("<value=name>", def.SpecializationName.Trim()).Trim();
            var desc = def.SpecializationDescription.Trim();
            var info = desc.Length == 0 ? "" : (UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "")
                .Replace("<value=object_info>", desc).Replace("<value=visited_text>", "").Trim();
            Node host = node.GetCanvasLayerNode() is { } layer ? layer : node.GetTree().Root;
            shown = Interaction.AdvTooltip.CommonObjectWindow(title, info, _ui.UiScale);
            shown.ZIndex = 100;
            shown.TopLevel = true;
            host.AddChild(shown);
            // Placed by the manager from the window's rect (006b7630 → 00885cb0), see TooltipManager.PlaceByWindow.
            shown.Position = TooltipManager.PlaceByWindow(node, shown.CustomMinimumSize, node.GetGlobalTransformWithCanvas() * mb.Position, _ui.UiScale);
        };
        node.MouseExited += Clear;
        node.TreeExiting += Clear;
    }

    const string ArtifactTable = "GameMechanics/RefTables/Artifacts.xdb";

    static System.Xml.Linq.XElement? ArtifactItem(string id) =>
        Game.Instance.Xdb.Load(ArtifactTable).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id)?.Element("obj");

    internal static Texture2D? ArtifactIcon(string id)
    {
        var href = (string?)ArtifactItem(id)?.Element("Icon")?.Attribute("href");
        return string.IsNullOrEmpty(href) ? null : Game.Instance.LoadTexture(XdbRef.Parse(href, ArtifactTable).Path);
    }

    internal static string ArtifactName(string id) =>
        Game.Instance.Db.Artifacts.TryGetValue(id, out var a) && a.Name.Length > 0 ? a.Name : id;

    public override void _UnhandledInput(InputEvent e)
    {
        // Esc/hero_screen keys (game/src/Input/HeroScreen.Input.cs); a right click never closes the screen.
        HandleHeroInput(e);
    }
}

static class NodeFind
{
    /// <summary>Follows a chain of descendant names (each looked up recursively under the previous).</summary>
    public static UiNode? GetNodeOrNullByNames(this Node start, IEnumerable<string> names)
    {
        Node? cur = start;
        foreach (var n in names) cur = cur?.FindChild(n, true, false);
        return cur as UiNode;
    }
}
