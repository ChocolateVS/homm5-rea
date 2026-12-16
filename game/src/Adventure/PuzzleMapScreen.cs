using Godot;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Xdb;
using H5Reborn.Town;
using H5Reborn.Ui;

namespace H5Reborn.Adventure;

/// <summary>
/// The puzzle map (UI/PuzzleMap): a top-down view of the land around the Tear of Asha under the 36 pieces of the
/// player's faction puzzle (UI/PuzzleMap/&lt;Faction&gt;.(PuzzleDesc).xdb); one share of the pieces is lifted per
/// obelisk visited and the Tear of Asha mark sits in the middle. Esc / P or the close button return to the map.
/// The pieces come off in the PuzzleDesc list order (0076d7b0: piece i is hidden when i &lt; the open count of the
/// puzzle's vf 0 = 00a7f8c0 less its third argument). The third argument is the pieces the opening obelisk visit just
/// opened (CObeliskLogEntry +0x14 = 00a7f880's delta → 0076d460 → cmd +0x18; 0 from the P key): those stay shown and are
/// queued on +0x184, which 0076d650 fades (vf 0xfc(1 − min(1, t / 3000 ms)), t from its first tick) and then hides.
/// The view's camera is the exe's puzzle camera (00594ad0, IPuzzleMapViewer vf 0 of the adventure screen): a new camera
/// (007d8760) given FOV = 00cf6490(screen H/W, 60°), pitch −π/2 (straight down), yaw 0, distance 35, near 1, far 1000
/// through its vf 0x34 (007d8290 copies 10 floats: those, then the anchor). The anchor is the tile it is given — the
/// puzzle's vf 0x18, the Tear of Asha's position stored at the map init (00a7f990 from 009962f0) — as 00434180 → 00420480
/// makes it: ((x + 0.5)·2, (y + 0.5)·2) at the terrain's height, our <c>AdvWorld.TileCenter</c>.
/// </summary>
public sealed partial class PuzzleMapScreen : Control
{
    // 00594ad0: 60° through 00cf6490, distance 35 (exe units = ours), near 1, far 1000.
    const float CamFov = 60f, CamDistance = 35f, CamNear = 1f, CamFar = 1000f;

    readonly AdventureScreen _adv;

    /// <summary>Dev (`--adventure-open=puzzle+N`): the view opens with N pieces off (screenshots of the land under them).</summary>
    internal static int? DevOpen;

    public PuzzleMapScreen(AdventureScreen adv, int justOpened = 0, System.Action? closed = null)
    {
        _adv = adv;
        _closed = closed;
        // The land around the grail is shown without the fog of war (shader globals, see AdvWorld).
        adv.World.SuppressWarFog = true;
        Name = "PuzzleMap";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        var me = adv.Session.Human;
        var grail = adv.Session.S.Grail ?? new Tile(adv.Session.Map.TilesX / 2, adv.Session.Map.TilesY / 2, 0);

        // The land around the grail, rendered from the adventure world straight down without the fog of war.
        AddChild(new ColorRect { Name = "Black", Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });
        var container = new SubViewportContainer { Name = "View", Stretch = true, MouseFilter = MouseFilterEnum.Ignore, Size = new Vector2(1024, 768) };
        _view = container;
        var vp = new SubViewport { World3D = adv.GetViewport().World3D, HandleInputLocally = false, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        var env = adv.GetViewport().World3D?.Environment?.Duplicate() as Godot.Environment;
        if (env != null) { env.FogEnabled = false; env.VolumetricFogEnabled = false; }
        var target = adv.World.TileCenter(grail);
        var cam = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Perspective, Near = CamNear, Far = CamFar,
            CullMask = ~(AdvWorld.ShroudLayer | AdvWorld.SkyLayer), Environment = env, Current = true,
        };
        vp.AddChild(cam);
        container.AddChild(vp);
        AddChild(container);
        // 00cf6490 then the projection 00cf7c30: the view (1024 × 768 layout, H/W 0.75) gets 60° across, the exe's extent.
        AdvCamera.SetProjection(cam, CamFov, new Vector2(1024, 768));
        cam.Position = target + new Vector3(0, CamDistance, 0);
        cam.LookAtFromPosition(cam.Position, target, Vector3.Forward);

        var ui = new UiScreen("UI/PuzzleMap.(WindowScreen).xdb");
        AddChild(ui);
        ui.Bus.On("close", Close);
        ui.SetVisible("UglyWindow", false);
        // 0076db30, after the pieces are laid out (0076d7b0 true): UglyWindow hidden, then UIGameRoot HERO_FIND_GRAIL_MUSIC
        // (007c46d0) played on the base screen's music player (0081af40: CBaseScreen +0xf4 → 0081b000 → 0066c820), the
        // non-loop player 005a5d90 uses for the grail found — on every opening of the puzzle map.
        H5Reborn.Audio.AudioSystem.PlayNamedMusicOnce("HERO_FIND_GRAIL_MUSIC");
        int open = DevOpen ?? adv.Session.Game.PuzzlePiecesOpen(me);
        _graal = ui.Find("GraalWindow");
        _pieces = AddPieces(this, me, open, justOpened, _lift);
        // BackgroundSimpleTexture draws unscaled from the window's top-left.
        if (ui.Find("FrameWindow") is { } frame && _frameTex != null)
            frame.AddChild(new TextureRect { Texture = _frameTex, StretchMode = TextureRect.StretchModeEnum.Keep, MouseFilter = MouseFilterEnum.Ignore, ShowBehindParent = true });
        TownUi.SetPicture(ui.Find("CloseButton"), _closeTex);
        // The Tear of Asha mark stays above the pieces.
        if (_graal != null) _graal.ZIndex = 1;
        if (ui.Find("CloseButton") is { } closeButton) closeButton.ZIndex = 2;
    }

    static string PuzzleFile(string race) => race switch
    {
        "TOWN_PRESERVE" => "Rampart", "TOWN_ACADEMY" => "Academy", "TOWN_DUNGEON" => "Dungeon", "TOWN_NECROMANCY" => "Necropolis",
        "TOWN_INFERNO" => "Inferno", "TOWN_FORTRESS" => "Dwarven", "TOWN_STRONGHOLD" => "Stronghold", _ => "Heaven",
    };

    readonly UiNode? _graal;
    static Texture2D? _frameTex, _closeTex;
    readonly SubViewportContainer _view;
    readonly Control _pieces;
    System.Action? _closed;
    /// <summary>The +0x184 queue: the pieces just opened, faded out over 3000 ms (00f3dd44) by 0076d650.</summary>
    readonly System.Collections.Generic.List<Control> _lift = new();
    double _liftMs = -1;

    /// <summary>
    /// Pieces are authored in 1024×768 screen pixels: the layer follows the stock layout through the Tear of
    /// Asha mark (GraalWindow, 64×64 at 480,352).
    /// </summary>
    public override void _Process(double delta)
    {
        if (_lift.Count > 0)
        {
            // 0076d650: the clock starts at the first tick; past 3000 ms every queued piece is hidden (vf 0x44(0)).
            _liftMs = _liftMs < 0 ? 0 : _liftMs + delta * 1000;
            if (_liftMs > 3000) { foreach (var c in _lift) c.Visible = false; _lift.Clear(); }
            else foreach (var c in _lift) c.Modulate = new Color(1, 1, 1, 1f - System.Math.Min(1f, (float)_liftMs / 3000f));
        }
        if (_graal == null || _graal.Size.X <= 0) return;
        // The UI is scaled by transform (UI scale), so the mark's global scale gives the layout factor.
        float k = _graal.GetGlobalTransform().Scale.X * _graal.Size.X / 64f;
        _pieces.Scale = new Vector2(k, k);
        _pieces.GlobalPosition = _graal.GlobalPosition - new Vector2(480, 352) * k;
        // The land view fills the 1024×768 puzzle screen only; black around it, as the stock BlackBorder windows.
        _view.GlobalPosition = _pieces.GlobalPosition;
        _view.Size = new Vector2(1024, 768) * k;
    }

    static Control AddPieces(Control host, PlayerState me, int open, int justOpened, System.Collections.Generic.List<Control> lift)
    {
        var desc = $"UI/PuzzleMap/{PuzzleFile(me.Race)}.(PuzzleDesc).xdb";
        var pieces = Game.Instance.Xdb.Load(desc).Root?.Element("pieces")?.Elements("Item").ToList() ?? new();
        var layer = new Control { Name = "Pieces", MouseFilter = MouseFilterEnum.Ignore };
        host.AddChild(layer);
        var root = Game.Instance.Xdb.Load(desc).Root;
        Texture2D? Tex(string el) => (string?)root?.Element(el)?.Attribute("href") is { Length: > 0 } h ? Game.Instance.LoadTexture(XdbRef.Parse(h, desc).Path) : null;
        // The faction's frame and close button (PuzzleDesc Frame / CloseButton*), set at run time like the original.
        _frameTex = Tex("Frame");
        _closeTex = Tex("CloseButtonActive");
        // 0076d7b0: piece i is hidden when i < open − justOpened; shown otherwise, and queued for the fade when i < open.
        for (int i = System.Math.Max(0, open - justOpened); i < pieces.Count; i++)
        {
            var href = (string?)pieces[i].Element("Texture")?.Attribute("href");
            if (string.IsNullOrEmpty(href) || Game.Instance.LoadTexture(XdbRef.Parse(href, desc).Path) is not { } tex) continue;
            var piece = new TextureRect
            {
                Texture = tex, MouseFilter = MouseFilterEnum.Ignore,
                Position = new Vector2((int?)pieces[i].Element("x") ?? 0, (int?)pieces[i].Element("y") ?? 0),
            };
            layer.AddChild(piece);
            if (i < open) lift.Add(piece);
        }
        return layer;
    }

    void Close()
    {
        _adv.World.SuppressWarFog = false;
        _adv.World.RefreshShroud();
        QueueFree();
        var closed = _closed;
        _closed = null;
        closed?.Invoke();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.P })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }
}
