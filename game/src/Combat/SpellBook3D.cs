using System.Globalization;
using System.Xml.Linq;
using Godot;
using H5.Assets.Model;
using H5.Combat;
using H5.Core.Xdb;
using H5Reborn.Render;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The original 3D spellbook, driven by UI/SpellBook/SpellBook.(SpellBookDesc).xdb
/// (or UI/OrcsSpellBook for warcry heroes): the animated book model with its anim set
/// (idle00, page01/page02 page turns), slot parts that receive a rendered "outliner"
/// texture per spell (icon in SpellIcon, name and cost at SpellTextPosition in the
/// UI/SpellBook texts SpellInBookCanCast / CanNotCast), school bookmarks, combat /
/// adventure tabs, page arrows, close part and the mana bookmark (SpellBookMark).
/// The battlefield behind fades to BackFadeValue over BackFadeDuration.
/// </summary>
public partial class SpellBook3D : Control
{
    public const string StandardDesc = "UI/SpellBook/SpellBook.(SpellBookDesc).xdb";
    public const string OrcDesc = "UI/OrcsSpellBook/OrcsSpellBook.(SpellBookDesc).xdb";
    const string Texts = "UI/SpellBook/SpellBookTexts.(WindowRelatedTexts).xdb";

    public event Action<SpellOption>? Chosen;
    /// <summary>An ability entry (school SPECIAL, FUN_00a34610) was picked.</summary>
    public event Action<AbilityOption>? AbilityChosen;
    /// <summary>
    /// Imbue Arrow is pending: its entry was picked and the book stayed open for the spell to imbue (E2E reads it).
    /// The combat screen's book listener (screen +0x174, vtable 00e1da6c): vf 0 = 00542f40 on a pick stores the spell
    /// as the armed one; a pick of SPELL_IMBUE_ARROW (FUN_00a34280: 0x3e) moves it to the second slot (screen +0x3a4),
    /// clears the armed one and returns false (the book stays open); with the second slot set the next pick swaps them
    /// (armed = Imbue Arrow, second = the picked spell) and casts (00542420: the second slot becomes the cast's param,
    /// 0054e5e0 +0x3c → 00984a00 arg 5 → case 0x3e). vf 1 = 0053ded0 enables, while it is set, only the spells
    /// FUN_00a34a50 accepts (Battle.Imbuable).
    /// </summary>
    public bool ImbueChoice;
    readonly Dictionary<string, AbilityOption> _imbue = new();
    public event Action? Closed;

    sealed record Desc(string Model, string AnimSet, string? Light, int[] First, int[] Second, int[] Schools,
        int Combat, int Adventure, int SP, int Close, int Next, int Prev, Vector2I Outliner, Rect2 IconRect, Vector2 TextPos,
        Color Highlight, float OverBright, Color SchoolHighlight, float BackFadeDuration, float BackFadeValue);

    sealed class Entry
    {
        public required string Spell;
        public SpellOption? Option;   // null when the hero can't cast it now
        /// <summary>The ability this entry uses (an ability entry usable now), else null.</summary>
        public AbilityOption? Ability;
        public int Cost;
        /// <summary>A worn wand's entry (artifact reference set, 00b541f0 â†’ FUN_00ca6550).</summary>
        public bool Wand;
        public bool Usable => Option != null || Ability != null;
    }

    readonly Desc _d;
    readonly ModelAsset _asset;
    readonly List<Entry> _all;
    readonly int _mana, _maxMana;
    readonly bool _orcs;
    Character _book = null!;
    MeshInstance3D? _mesh;
    Camera3D _cam = null!;
    SubViewport _vp = null!;
    /// <summary>The bookmark index (+0x19c): 0 Combat tab, 1 Adventure tab, 2..6 PartSpellSchools[0..4] (006867c0).</summary>
    int _bookmark;
    int _page;
    bool _turning;
    readonly Dictionary<int, (Entry? E, ShaderMaterial Mat)> _slots = new();
    BookLit.Light _light;
    int? _hoverPart;

    /// <summary>
    /// The book state a hero keeps between openings (006867c0 restores the bookmark +0x19c and the per-bookmark first-spell
    /// indices +0x190 from the hero, vfunc 0x238; on close 00683040 stores them back through a command, 0067fc80, when
    /// +0x244 is set; every caller sets it). The command (vtable 00e0d82c, execute 00426a20) sets it through IHero
    /// vf 0x120 = 00b5aa40 (bookmark, interface +0xa0) and vf 0x124 = 00b5ad40 (indices, +0xa4), so it is world state:
    /// the caller passes the hero's HeroState.SpellBookmark / SpellBookFirst in and sends <see cref="PageSaved"/> back as
    /// SetHeroPageCmd.
    /// </summary>
    public event Action<int, int[]>? PageSaved;
    /// <summary>+0x190: the first-spell index of each bookmark (an empty hero vector reads as zeros).</summary>
    readonly int[] _first = new int[H5.Adventure.Engine.Adventure.BookBookmarks];
    readonly bool _keepPage;
    /// <summary>+0x246: the reversed level order, toggled by clicking the current bookmark again (00685f60).</summary>
    bool _reverse;

    public SpellBook3D(IReadOnlyCollection<string> knownSpells, IReadOnlyList<SpellOption> castable, int mana, int maxMana, bool warcries, bool adventure = false, (int Bookmark, IReadOnlyList<int> First)? heroPage = null, bool heroCaster = true, IReadOnlyList<AbilityOption>? abilities = null, IReadOnlyList<string>? wandSpells = null)
    {
        _keepPage = heroPage != null;
        Name = "SpellBook3D";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        _orcs = warcries;
        _d = LoadDesc(warcries ? OrcDesc : StandardDesc);
        _asset = new ModelLoader(Game.Instance.Xdb).Load(_d.Model);
        _mana = mana;
        _maxMana = maxMana;
        var byId = castable.Where(o => !o.Wand).ToDictionary(o => o.Spell);
        var wandById = castable.Where(o => o.Wand).GroupBy(o => o.Spell).ToDictionary(g => g.Key, g => g.First());
        // The caster's whole spell list (hero vfunc 0xcc / creature vfunc 0x248); each bookmark filters it (00684830,
        // orc book 0067cd10) and sorts it (00689140).
        _all = knownSpells.Distinct()
            .Select(id => (id, def: Game.Instance.Db.Spell(id)))
            .Where(x => x.def != null)
            .Select(x => new Entry { Spell = x.id, Option = byId.GetValueOrDefault(x.id), Cost = byId.GetValueOrDefault(x.id)?.ManaCost ?? x.def!.ManaCost })
            .ToList();
        // The worn wands' entries follow (00b56cd0: 00b541f0 per artifact after the rebuild); a wand of a spell also
        // known is a second entry of that spell, cast with a charge (Battle.WandFor). Wand order, one per wand.
        foreach (var w in wandSpells ?? Array.Empty<string>())
            if (Game.Instance.Db.Spell(w) is { } wd)
                _all.Add(new Entry { Spell = w, Wand = true, Option = wandById.GetValueOrDefault(w), Cost = wd.ManaCost });
        // The abilities usable now, each on its entry (AbilityBook.EntryFor; Imbue Arrow's per-spell options share
        // SPELL_IMBUE_ARROW and the opener asks for the spell).
        foreach (var ab in abilities ?? Array.Empty<AbilityOption>())
        {
            if (ab.Ability.StartsWith("IMBUE_ARROW:")) _imbue[ab.Ability["IMBUE_ARROW:".Length..]] = ab;
            if (!AbilityBook.IsBookAbility(ab.Ability) || AbilityBook.EntryFor(ab.Ability) is not { } entry) continue;
            if (_all.Find(e => e.Spell == entry) is { } have) { have.Ability ??= ab; continue; }
            _all.Add(new Entry { Spell = entry, Ability = ab, Cost = Game.Instance.Db.Spell(entry)!.ManaCost });
        }
        if (_orcs)
        {
            // Orc book ctor 0067e940: bookmark +0x190 = (adventure flag == 0), i.e. warcries (1) in combat, adventure
            // spells (0) on the map; not restored from the hero.
            _bookmark = adventure ? 0 : 1;
        }
        else if (!heroCaster)
        {
            // 006867c0: for the non-hero casters (the fourth and fifth caster casts, 0067f5b0 / 006878e0) the bookmark
            // is 0 (Combat tab) and every first-spell index 0.
            _bookmark = 0;
        }
        else
        {
            // 006867c0: the hero's bookmark and first-spell indices (IHero vf 0x238 = 00b4d480). A hero who has not closed
            // the book yet holds bookmark 0 (the hero constructor 00b58950 writes +0xbc = 0) and an empty vector (+0xc0),
            // read here as zeros. The adventure flag forces the Adventure tab (1), otherwise a saved Adventure tab becomes
            // the Combat tab (0); the shown spread is that bookmark's first-spell index.
            var saved = heroPage ?? (0, Array.Empty<int>());
            for (int i = 0; i < _first.Length && i < saved.First.Count; i++) _first[i] = saved.First[i];
            _bookmark = adventure ? 1 : saved.Bookmark == 1 ? 0 : saved.Bookmark;
            if (_bookmark < 0 || _bookmark >= _first.Length) _bookmark = 0;
            _page = Math.Max(0, _first[_bookmark]) / 6;
            if (_page * 6 >= SchoolSpells().Count) _page = 0;
        }
    }

    /// <summary>
    /// The spell sort (00689280 with comparator 00688d50): a merge over residue classes (strided sorted runs, the stride
    /// halved from the largest power of two below n down to 1, 00688e50), reproduced as is because the comparator is not a
    /// strict order. a before b: different schools by the table 00f38a94 (destructive 0, light 2, dark 1, summoning 3,
    /// adventure 4, special 7, runic 5, warcries 6, none 8); same school: by the level of the base spell (mass spells
    /// 00a33e20 and empowered spells 00a33f70 map to their base), lower first, higher first when <paramref name="reverse"/>
    /// (+0x246), then by the base's SpellID; same base: the base spell before its variant.
    /// </summary>
    static List<Entry> ExeSort(List<Entry> list, bool reverse)
    {
        int n = list.Count;
        if (n < 2) return list;
        var src = list.ToArray();
        var dst = new Entry[n];
        int w = 0x40000000;
        while (n <= w) w >>= 1;
        for (; w != 0; w >>= 1)
        {
            if (n < w * 2) Array.Copy(src, n - w, dst, n - w, w);
            int pairs = Math.Min(w, n - w);
            for (int k = 0; k < pairs; k++)
            {
                int l = k, r = k + w, o = k;
                while (true)
                {
                    if (!Before(src[l], src[r], reverse))
                    {
                        dst[o] = src[r]; o += w; r += 2 * w;
                        if (r >= n) { for (; l < n; l += 2 * w, o += w) dst[o] = src[l]; break; }
                    }
                    else
                    {
                        dst[o] = src[l]; o += w; l += 2 * w;
                        if (l >= n) { for (; r < n; r += 2 * w, o += w) dst[o] = src[r]; break; }
                    }
                }
            }
            (src, dst) = (dst, src);
        }
        return src.ToList();
    }

    static readonly int[] SchoolSortOrder = { 0, 2, 1, 3, 4, 7, 5, 6, 8 };

    static int SchoolNumber(string? school) => school switch
    {
        "MAGIC_SCHOOL_DESTRUCTIVE" => 0, "MAGIC_SCHOOL_DARK" => 1, "MAGIC_SCHOOL_LIGHT" => 2, "MAGIC_SCHOOL_SUMMONING" => 3,
        "MAGIC_SCHOOL_ADVENTURE" => 4, "MAGIC_SCHOOL_RUNIC" => 5, "MAGIC_SCHOOL_WARCRIES" => 6, "MAGIC_SCHOOL_SPECIAL" => 7,
        _ => 8,
    };

    /// <summary>00a33e20 (mass to base) / 00a33f70 (empowered to base), by SpellID name.</summary>
    static string? BaseOf(string spell) => spell switch
    {
        "SPELL_MASS_CURSE" => "SPELL_CURSE", "SPELL_MASS_DISRUPTING_RAY" => "SPELL_DISRUPTING_RAY", "SPELL_MASS_SLOW" => "SPELL_SLOW",
        "SPELL_MASS_FORGETFULNESS" => "SPELL_FORGETFULNESS", "SPELL_MASS_PLAGUE" => "SPELL_PLAGUE", "SPELL_MASS_WEAKNESS" => "SPELL_WEAKNESS",
        "SPELL_MASS_BLESS" => "SPELL_BLESS", "SPELL_MASS_DISPEL" => "SPELL_DISPEL", "SPELL_MASS_STONESKIN" => "SPELL_STONESKIN",
        "SPELL_MASS_DEFLECT_ARROWS" => "SPELL_DEFLECT_ARROWS", "SPELL_MASS_BLOODLUST" => "SPELL_BLOODLUST", "SPELL_MASS_HASTE" => "SPELL_HASTE",
        "SPELL_EMPOWERED_MAGIC_ARROW" => "SPELL_MAGIC_ARROW", "SPELL_EMPOWERED_MAGIC_FIST" => "SPELL_MAGIC_FIST",
        "SPELL_EMPOWERED_LIGHTNING_BOLT" => "SPELL_LIGHTNING_BOLT", "SPELL_EMPOWERED_ICE_BOLT" => "SPELL_ICE_BOLT",
        "SPELL_EMPOWERED_FIREBALL" => "SPELL_FIREBALL", "SPELL_EMPOWERED_FROST_RING" => "SPELL_FROST_RING",
        "SPELL_EMPOWERED_CHAIN_LIGHTNING" => "SPELL_CHAIN_LIGHTNING", "SPELL_EMPOWERED_METEOR_SHOWER" => "SPELL_METEOR_SHOWER",
        "SPELL_EMPOWERED_IMPLOSION" => "SPELL_IMPLOSION", "SPELL_EMPOWERED_ARMAGEDDON" => "SPELL_ARMAGEDDON",
        "SPELL_EMPOWERED_STONE_SPIKES" => "SPELL_STONE_SPIKES", "SPELL_EMPOWERED_DEEP_FREEZE" => "SPELL_DEEP_FREEZE",
        _ => null,
    };

    static bool Before(Entry a, Entry b, bool reverse)
    {
        var db = Game.Instance.Db;
        int sa = SchoolNumber(db.Spell(a.Spell)?.School), sb = SchoolNumber(db.Spell(b.Spell)?.School);
        if (sa != sb)
        {
            foreach (var s in SchoolSortOrder)
            {
                if (s == sa) return true;
                if (s == sb) return false;
            }
            return true;
        }
        string xa = BaseOf(a.Spell) ?? a.Spell, xb = BaseOf(b.Spell) ?? b.Spell;
        if (xa != xb)
        {
            int la = db.Spell(xa)?.Level ?? 0, lb = db.Spell(xb)?.Level ?? 0;
            if (la < lb) return !reverse;
            if (la > lb) return reverse;
            return (db.Spell(xa)?.Index ?? -1) < (db.Spell(xb)?.Index ?? -1);
        }
        if (BaseOf(a.Spell) != null) return false;
        // The last test reads the list entry's first field (its artifact reference, 00688df1: a before b when it is 0):
        // a spell listed twice â€” a mana entry and a wand's â€” shows the mana entry first.
        return !a.Wand;
    }

    /// <summary>
    /// 00684830 (the list for bookmark <paramref name="bm"/>): SPELL_DEBUG_TELEPORT (0xd0) and SPELL_TIME_SHIFT (0xf0)
    /// never; spells outside the runic (5) and warcry (6) schools go to the Combat tab (0) unless they are adventure
    /// spells (school 4, 00a34580) and to the Adventure tab (1) if they are; bookmark 2 = destructive (0), 3 = light (2),
    /// 4 = dark (1), 5 = summoning (3), 6 = special (7), warcries (6) and runic (5).
    /// </summary>
    bool OnBookmark(int bm, string spell)
    {
        if (spell is "SPELL_DEBUG_TELEPORT" or "SPELL_TIME_SHIFT") return false;
        if (_orcs)
        {
            // 0067cd10 (0067ce40..0067cecb): entries that are abilities (00a34610: school SPECIAL or entry 0x43), warcries
            // (00a345e0) or adventure spells (00a34580) are kept; bookmark 1 takes the non-adventure ones, bookmark 0
            // the adventure ones (Dark Ritual, 0x43, is an adventure entry).
            var sc = Game.Instance.Db.Spell(spell)?.School;
            bool adv = sc == "MAGIC_SCHOOL_ADVENTURE";
            return bm == 1 ? !adv && sc is "MAGIC_SCHOOL_WARCRIES" or "MAGIC_SCHOOL_SPECIAL" : adv;
        }
        var school = Game.Instance.Db.Spell(spell)?.School ?? "MAGIC_SCHOOL_NONE";
        if (school is not ("MAGIC_SCHOOL_RUNIC" or "MAGIC_SCHOOL_WARCRIES"))
        {
            bool adv = school == "MAGIC_SCHOOL_ADVENTURE";
            if (bm == 0 && !adv || bm == 1 && adv) return true;
        }
        return bm switch
        {
            2 => school == "MAGIC_SCHOOL_DESTRUCTIVE",
            3 => school == "MAGIC_SCHOOL_LIGHT",
            4 => school == "MAGIC_SCHOOL_DARK",
            5 => school == "MAGIC_SCHOOL_SUMMONING",
            6 => school is "MAGIC_SCHOOL_SPECIAL" or "MAGIC_SCHOOL_WARCRIES" or "MAGIC_SCHOOL_RUNIC",
            _ => false,
        };
    }

    /// <summary>The book part of bookmark <paramref name="bm"/> (006867c0: Combat, Adventure, PartSpellSchools; orc book
    /// 0067e940: PartSpellsCombat carries 1, PartSpellsAdventure 0).</summary>
    int BookmarkPart(int bm) => _orcs ? bm switch { 0 => _d.Adventure, 1 => _d.Combat, _ => -1 } : bm switch { 0 => _d.Combat, 1 => _d.Adventure, _ => bm - 2 < _d.Schools.Length ? _d.Schools[bm - 2] : -1 };

    static string SchoolOf(Entry e) => Game.Instance.Db.Spell(e.Spell)?.School ?? "";

    static Desc LoadDesc(string path)
    {
        var r = Game.Instance.Xdb.Load(path).Root!;
        string H(string n) => XdbRef.Parse((string?)r.Element(n)?.Attribute("href"), path).Path;
        int[] L(string n) => r.Element(n)?.Elements("Item").Select(i => int.Parse(i.Value, CultureInfo.InvariantCulture)).ToArray() ?? Array.Empty<int>();
        int I(string n) => int.TryParse(r.Element(n)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1;
        float F(XElement? e) => e == null ? 0 : float.Parse(e.Value, CultureInfo.InvariantCulture);
        Color C(string n) => new(F(r.Element(n)?.Element("x")), F(r.Element(n)?.Element("y")), F(r.Element(n)?.Element("z")));
        var icon = r.Element("SpellIcon");
        return new Desc(H("Model"), H("AnimSet"), H("Light"), L("PartSpellsFirstPage"), L("PartSpellsSecondPage"), L("PartSpellSchools"),
            I("PartSpellsCombat"), I("PartSpellsAdventure"), I("PartSP"), I("PartClose"), I("PartNextPage"), I("PartPrevPage"),
            new Vector2I((int)F(r.Element("OutlinerSize")?.Element("x")), (int)F(r.Element("OutlinerSize")?.Element("y"))),
            new Rect2(F(icon?.Element("x1")), F(icon?.Element("y1")), F(icon?.Element("x2")) - F(icon?.Element("x1")), F(icon?.Element("y2")) - F(icon?.Element("y1"))),
            new Vector2(F(r.Element("SpellTextPosition")?.Element("x")), F(r.Element("SpellTextPosition")?.Element("y"))),
            C("SpellHighlightMaterial"), F(r.Element("SpellHighlightMaterialOverBright")), C("SchoolHighlightColor"),
            F(r.Element("BackFadeDuration")), F(r.Element("BackFadeValue")));
    }

    static string? Text(string name)
    {
        var root = Game.Instance.Xdb.Load(Texts).Root!;
        var item = root.Descendants("Item").FirstOrDefault(i => (string?)i.Element("TextName") == name);
        return item == null ? null : Game.Instance.Xdb.ReadText((string?)item.Element("text")?.Attribute("href"), Texts);
    }

    public override void _Ready()
    {
        // Battlefield fade (BackFadeValue is the remaining brightness).
        var fade = new ColorRect { Color = new Color(0, 0, 0, 0), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(fade);
        CreateTween().TweenProperty(fade, "color:a", 1f - _d.BackFadeValue, _d.BackFadeDuration);

        var container = new SubViewportContainer { AnchorRight = 1, AnchorBottom = 1, Stretch = true, MouseFilter = MouseFilterEnum.Ignore };
        _vp = new SubViewport { OwnWorld3D = true, TransparentBg = true, HandleInputLocally = false };
        container.AddChild(_vp);
        AddChild(container);

        var env = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.ClearColor };
        _vp.AddChild(new WorldEnvironment { Environment = env });

        // The book's own AmbientLight record (SpellBookDesc Light) with the original lighting formula (BookLit): the
        // book is drawn in its own viewport over a live battle / map whose light owns the shared H5Lit globals, so the
        // record goes into material uniforms. (Godot-lit materials with a guessed sun made the book grey and dim.)
        _light = BookLit.Load(_d.Light is { Length: > 0 } lp && Game.Instance.Fs.Exists(lp) ? Game.Instance.Xdb.Load(lp).Root : null);
        bool original = ModelBuilder.UseOriginalLighting;
        ModelBuilder.UseOriginalLighting = false;
        try { _book = CharacterBuilder.BuildFromModel(_d.Model, _d.AnimSet, "SpellBook"); }
        finally { ModelBuilder.UseOriginalLighting = original; }
        _vp.AddChild(_book);
        _mesh = _book.FindChild("Mesh", recursive: true, owned: false) as MeshInstance3D;
        foreach (var mi in _book.FindChildren("*", nameof(MeshInstance3D), true, false).Cast<MeshInstance3D>())
            for (int i = 0; i < mi.GetSurfaceOverrideMaterialCount(); i++)
                if (mi.GetActiveMaterial(i) is StandardMaterial3D sm) mi.SetSurfaceOverrideMaterial(i, BookLit.From(_light, sm));
        if (_book.Has(IdleKind)) _book.Play(IdleKind, loop: true);

        // Top-down camera (model Z-up → Godot Y-up; page top is model +Y = Godot −Z).
        _cam = new Camera3D { Fov = 40, Near = 0.5f, Far = 200f, KeepAspect = _orcs ? Camera3D.KeepAspectEnum.Width : Camera3D.KeepAspectEnum.Height };
        _vp.AddChild(_cam);
        if (_orcs) FrameScroll();
        else FrameBook();

        BuildSlots();
        RefreshPage();
        if (Game.Instance.Fs.Exists("Sounds/_(Sound)/Interface/spellbook.xdb")) Audio.SoundLibrary.Play("Sounds/_(Sound)/Interface/spellbook.xdb", this);
    }

    /// <summary>
    /// Where the book's six spell slots lie on screen. The book constructor 006867c0 (when the tutorial screen
    /// N_SPELLBOOK_SCREEN_ID is known, 0066f260) lays six MB_CastSpell windows over them at fixed rectangles of a 1024 × 768
    /// screen scaled by the screen size (constants 00e30f74..00e30fbc, ×width/1024 00e12f00, ×height/768 00e30fc0): left
    /// column (317, 99)–(409, 180), (307, 222)–(403, 310), (295, 358)–(397, 453); right column (620, 100)–(711, 180),
    /// (626, 222)–(722, 309), (632, 358)–(734, 453) — the book as the exe draws it at 4:3, wider towards the bottom.
    /// The camera itself is not traced: ours is the perspective camera that puts the resting page's slots (the left
    /// page's posed parts 10 / 11 / 12, the right page mirrored) on those 24 edges with an rms error of 0.3 px — vertical
    /// Fov 31°, looking down 62° from the horizontal from 19.65 units, at (−0.036, 1.4, 2.107) in the model's frame
    /// (each rectangle then covers its slot's texture x 163..349 of 512, y 65..217 of 256: icon and caption). Other
    /// aspects keep the vertical framing (inferred).
    /// </summary>
    void FrameBook()
    {
        const float Fov = 30.97f, Pitch = 62.05f, Dist = 19.65f;
        _cam.Fov = Fov;
        var target = new Vector3(-0.036f, 1.4f, 2.107f);
        float a = Mathf.DegToRad(Pitch);
        _cam.LookAtFromPosition(target + new Vector3(0, Mathf.Sin(a), Mathf.Cos(a)) * Dist, target, Vector3.Up);
    }

    /// <summary>
    /// The orc book (UI/OrcsSpellBook, model SpellBook_H5A2) is a hanging scroll: in its idle poses the parchment stands
    /// upright, so the top-down view that frames the lying spellbook sees only its rod (the spell parts ~5 px tall, no
    /// warcry could be clicked). Both descs give the same SpellbookCenterPosition (desc +0xc8, read by 0051a820 and used
    /// by 0067d950 → 00cf8620), so the exe's view is not told apart by the desc; the camera the exe uses for the book
    /// scene is not traced. Ours faces the posed spell parts: it looks against the normal of the parchment as drawn
    /// (skinned pose of the current idle, 0067d950: idle01 / idle02 by bookmark), from the side its slots face, the slot textures upright (texture
    /// V down = screen down) and the posed scroll filling 1.06 of the view (width or height, whichever is tighter).
    /// </summary>
    void FrameScroll()
    {
        if (_mesh == null) return;
        _book.Player.Advance(0);
        if (_mesh.BakeMeshFromCurrentSkeletonPose() is not { } baked) return;
        var xf = _mesh.GlobalTransform;
        // The orientation from the largest slot triangle of the side shown (the two page part lists lie back to back on
        // the parchment; its UV gives the texture's right / down directions).
        Vector3 right = Vector3.Zero, down = Vector3.Zero, facing = Vector3.Zero;
        float best = 0;
        foreach (var part in SpellParts)
        {
            if (part < 0 || part >= baked.GetSurfaceCount()) continue;
            var arr = baked.SurfaceGetArrays(part);
            var v = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uv = arr[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var idx = arr[(int)Mesh.ArrayType.Index].AsInt32Array();
            if (uv.Length != v.Length) continue;
            for (int t = 0; t + 2 < (idx.Length > 0 ? idx.Length : v.Length); t += 3)
            {
                int a = idx.Length > 0 ? idx[t] : t, b = idx.Length > 0 ? idx[t + 1] : t + 1, c = idx.Length > 0 ? idx[t + 2] : t + 2;
                Vector3 p0 = xf * v[a], e1 = xf * v[b] - p0, e2 = xf * v[c] - p0;
                facing += e1.Cross(e2);
                float area = e1.Cross(e2).Length();
                Vector2 d1 = uv[b] - uv[a], d2 = uv[c] - uv[a];
                float det = d1.X * d2.Y - d2.X * d1.Y;
                if (area <= best || Mathf.Abs(det) < 1e-8f) continue;
                best = area;
                right = (e1 * d2.Y - e2 * d1.Y) / det;   // dP/du
                down = (e2 * d1.X - e1 * d2.X) / det;    // dP/dv
            }
        }
        if (best <= 0 || right.LengthSquared() < 1e-12f || down.LengthSquared() < 1e-12f) return;
        var r = right.Normalized();
        var up = (-down - r * (-down).Dot(r)).Normalized();
        // Camera +Z (toward the viewer): the side the slot faces turn to (their triangles' summed normal as wound), where
        // they are drawn; the slot textures then read upright.
        var back = r.Cross(up).Normalized();
        if (facing.Dot(back) < 0) back = -back;
        // Extent of the scroll's interactive parts (spell slots, bookmarks, mana mark, close) in the view plane.
        float minR = float.MaxValue, maxR = float.MinValue, minU = float.MaxValue, maxU = float.MinValue;
        var sum = Vector3.Zero;
        int n = 0;
        foreach (var s in SpellParts.Append(_d.Combat).Append(_d.Adventure).Append(_d.SP).Append(_d.Close))
            if (s >= 0 && s < baked.GetSurfaceCount())
            foreach (var p in baked.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                var w = xf * p;
                sum += w; n++;
                minR = Mathf.Min(minR, w.Dot(r)); maxR = Mathf.Max(maxR, w.Dot(r));
                minU = Mathf.Min(minU, w.Dot(up)); maxU = Mathf.Max(maxU, w.Dot(up));
            }
        if (n == 0) return;
        // The other parts (parchment, rods, ornaments) widen it, except one taller than twice that extent (the hanging
        // cord, part 1, reaches far above the parchment).
        float h0 = maxU - minU;
        for (int s = 0; s < baked.GetSurfaceCount(); s++)
        {
            var vs0 = baked.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (vs0.Length == 0) continue;
            float lo = vs0.Min(p => (xf * p).Dot(up)), hi = vs0.Max(p => (xf * p).Dot(up));
            if (hi - lo > 2 * h0) continue;
            foreach (var p in vs0)
            {
                var w = xf * p;
                minR = Mathf.Min(minR, w.Dot(r)); maxR = Mathf.Max(maxR, w.Dot(r));
                minU = Mathf.Min(minU, w.Dot(up)); maxU = Mathf.Max(maxU, w.Dot(up));
            }
        }
        var mean = sum / n;
        var center = mean - r * (mean.Dot(r) - (minR + maxR) / 2) - up * (mean.Dot(up) - (minU + maxU) / 2);
        // KeepAspect Width: Fov is horizontal; the vertical half-angle follows the viewport's aspect.
        float tanH = Mathf.Tan(Mathf.DegToRad(_cam.Fov) / 2);
        var vs = GetViewportRect().Size;
        float tanV = tanH * (vs.X > 0 ? vs.Y / vs.X : 9f / 16f);
        float dist = Mathf.Max((maxR - minR) * 1.06f / 2 / tanH, (maxU - minU) * 1.06f / 2 / tanV);
        _cam.LookAtFromPosition(center + back * dist, center, up);
    }

    (Vector3 Min, Vector3 Max) Bounds(IEnumerable<int> parts)
    {
        var min = new Vector3(1e9f, 1e9f, 1e9f);
        var max = -min;
        foreach (var i in parts)
        {
            if (i < 0 || i >= _asset.Mesh.Parts.Count) continue;
            foreach (var p in _asset.Mesh.Parts[i].Positions)
            {
                var g = ModelBuilder.ToGodot(p);
                min = min.Min(g);
                max = max.Max(g);
            }
        }
        return (min, max);
    }

    // ---------------------------------------------------------------- slot textures

    void BuildSlots()
    {
        if (_mesh?.Mesh is not ArrayMesh mesh) return;
        foreach (var part in _d.First.Concat(_d.Second).Append(_d.SP))
        {
            if (part < 0 || part >= mesh.GetSurfaceCount()) continue;
            var mat = BookLit.Create(_light, null, blend: true, twoSided: true);
            mat.SetShaderParameter("opacity", 0f);
            _mesh.SetSurfaceOverrideMaterial(part, mat);
            _slots[part] = (null, mat);
        }
    }

    /// <summary>
    /// The mana bookmark's texture (00685380): its own 128x128 texture (0x80 x 0x80, not OutlinerSize) with the
    /// SpellBookMark text placed at (128*0.05, 128*0.125) (constants 00e12f18 / 00e11c84); the text box is taken to
    /// run to the texture's edge (its extent is not decoded).
    /// </summary>
    static readonly Vector2I MarkSize = new(128, 128);
    static readonly Vector2 MarkTextPos = new(128 * 0.05f, 128 * 0.125f);

    /// <summary>Renders an outliner texture: icon + markup text, transparent elsewhere.</summary>
    Texture2D Outline(Texture2D? icon, string? markup, bool markText = false)
    {
        var size = markText ? MarkSize : _d.Outliner;
        var vp = new SubViewport { Size = size, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Once, Disable3D = true };
        var root = new Control { Size = size };
        vp.AddChild(root);
        if (icon != null)
            root.AddChild(new TextureRect { Texture = icon, Position = _d.IconRect.Position, Size = _d.IconRect.Size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale });
        if (!string.IsNullOrEmpty(markup))
        {
            // Spell slots put the text at SpellTextPosition; the mana bookmark draws it at MarkTextPos in its own texture.
            var text = markText
                ? new BitmapText { Markup = markup, Position = MarkTextPos, Size = size - MarkTextPos }
                : new BitmapText { Markup = markup, Position = _d.TextPos - new Vector2(0, 8), Size = new Vector2(_d.Outliner.X - _d.TextPos.X, _d.Outliner.Y - _d.TextPos.Y + 8) };
            root.AddChild(text);
        }
        AddChild(vp);
        return vp.GetTexture();
    }

    /// <summary>The current bookmark's list, sorted (00689140; the orc book always in the normal order, 0067cede).</summary>
    List<Entry> SchoolSpells() => BookmarkSpells(_bookmark);

    List<Entry> BookmarkSpells(int bm) => ExeSort(_all.Where(e => OnBookmark(bm, e.Spell)).ToList(), !_orcs && _reverse);

    // H5_Game.exe 00686020 / 00686080: the index of the first shown spell (+0x190[school], reset to 0 when the school is
    // picked, 00685f60);
    // a spread shows six spells and Next / Prev move it by six while spells remain / it is above 0.
    int PageCount => Math.Max(1, (SchoolSpells().Count + 5) / 6);

    void FillSet(int[] set, IReadOnlyList<Entry?> entries)
    {
        for (int i = 0; i < set.Length; i++)
        {
            if (!_slots.TryGetValue(set[i], out var slot)) continue;
            Entry? e = i < entries.Count ? entries[i] : null;
            Texture2D? tex = null;
            if (e != null)
            {
                var def = Game.Instance.Db.Spell(e.Spell)!;
                var iconHref = (string?)Game.Instance.Xdb.Load(def.SourcePath).Root?.Element("Texture")?.Attribute("href");
                var icon = iconHref != null ? UiResources.Instance.Texture(XdbRef.Parse(iconHref, def.SourcePath).Path) : null;
                var cost = (Text("mana") ?? "Mana: <value=cost>").Replace("<value=cost>", e.Cost.ToString());
                var markup = (Text(IsUsable(e) ? "SpellInBookCanCast" : "SpellInBookCanNotCast") ?? "<center><value=spell_name><br><value=spell_cost>")
                    .Replace("<value=spell_name>", CombatLogText.Escape(def.Name)).Replace("<value=spell_cost>", cost);
                tex = Outline(icon, markup);
            }
            BookLit.SetTexture(slot.Mat, tex);
            _slots[set[i]] = (e, slot.Mat);
        }
    }

    /// <summary>The six spells of spread <paramref name="page"/> (null where there is none).</summary>
    Entry?[] Spread(int page)
    {
        var spells = SchoolSpells();
        return Enumerable.Range(page * 6, 6).Select(i => i < spells.Count ? spells[i] : null).ToArray();
    }

    void RefreshPage()
    {
        // 00685270 without a turn: the static pages (PartSpellsFirstPage) show the spread, the turning page
        // (PartSpellsSecondPage) is empty.
        if (_orcs)
        {
            // Orc book 0067d950: both bookmark lists are built (0067cd10 with 0 and 1); 0067d4a0 fills each part list
            // from the start of its list (param 5 = 0 / 4 is the slot-texture offset, +0x208 / +0x214, not a list
            // offset): PartSpellsFirstPage (4 slots, the side idle01 shows) the adventure list, PartSpellsSecondPage
            // (8 slots, the side idle02 shows) the warcry / ability list. No spreads.
            FillSet(_d.First, BookmarkSpells(0).Cast<Entry?>().ToList());
            FillSet(_d.Second, BookmarkSpells(1).Cast<Entry?>().ToList());
            RefreshMarks();
            return;
        }
        FillSet(_d.First, Spread(_page));
        FillSet(_d.Second, Array.Empty<Entry?>());
        RefreshMarks();
    }

    /// <summary>The resting animation: idle00 (book); the orc book loops idle01 on bookmark 0 and idle02 on bookmark 1
    /// (0067d950: animation index +0x1b8 = 0 / 1, looped; set order idle01, idle02, page01, page02).</summary>
    string IdleKind => _orcs ? (_bookmark == 0 ? "idle01" : "idle02") : "idle00";

    /// <summary>
    /// Orc book bookmark change (0067e2a0 input_tab: to the other bookmark; 0067e2e0 input_next_page: 0 → 1;
    /// 0067e320 input_previous_page: 1 → 0; 0067e3a0 MB_Button_School: to the part's bookmark unless current): the turn
    /// animation +0x1b8 is page01 going to bookmark 1 and page02 going to 0, then the lists are refilled (0067d950).
    /// </summary>
    async Task OrcTurn(int bm)
    {
        if (bm == _bookmark) return;
        _turning = true;
        _bookmark = bm;
        var kind = bm == 1 ? "page01" : "page02";
        if (_book.Has(kind))
        {
            _book.Play(kind);
            await ToSignal(_book.Player, AnimationMixer.SignalName.AnimationFinished);
        }
        RefreshPage();
        if (_book.Has(IdleKind)) _book.Play(IdleKind, loop: true);
        FrameScroll();
        _turning = false;
    }

    void RefreshMarks()
    {
        if (_slots.TryGetValue(_d.SP, out var sp))
        {
            var markup = (Text(_orcs ? "OrcSpellBookMark" : "SpellBookMark") is { Length: > 0 } t ? t : Text("SpellBookMark") ?? "")
                .Replace("<value=sp_current>", _mana.ToString()).Replace("<value=sp_maximum>", _maxMana.ToString());
            BookLit.SetTexture(sp.Mat, Outline(null, markup, markText: true));
        }
        SetPartVisible(_d.Next, _page + 1 < PageCount);
        SetPartVisible(_d.Prev, _page > 0);
        // Selected school bookmark glows with SchoolHighlightColor.
        for (int bm = 0; bm < 7; bm++)
            if (BookmarkPart(bm) is >= 0 and var part) HighlightPart(part, bm == _bookmark ? _d.SchoolHighlight : null);
    }

    readonly Dictionary<int, Material?> _baseMaterials = new();
    /// <summary>The book's own (unhighlighted) material per bookmark part.</summary>
    readonly Dictionary<int, ShaderMaterial> _litParts = new();

    void SetPartVisible(int part, bool visible)
    {
        if (_mesh?.Mesh is not ArrayMesh mesh || part < 0 || part >= mesh.GetSurfaceCount()) return;
        if (visible) { if (_baseMaterials.Remove(part, out var m)) _mesh.SetSurfaceOverrideMaterial(part, m); }
        else
        {
            _baseMaterials.TryAdd(part, _mesh.GetSurfaceOverrideMaterial(part));
            _mesh.SetSurfaceOverrideMaterial(part, new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(0, 0, 0, 0) });
        }
    }

    void HighlightPart(int part, Color? glow)
    {
        if (_mesh?.Mesh is not ArrayMesh mesh || part < 0 || part >= mesh.GetSurfaceCount()) return;
        if (_slots.TryGetValue(part, out var slot))
        {
            BookLit.SetGlow(slot.Mat, glow);
            return;
        }
        if (!_litParts.TryGetValue(part, out var baseMat))
        {
            if (_mesh.GetSurfaceOverrideMaterial(part) is not ShaderMaterial lit) return;
            _litParts[part] = baseMat = lit;
        }
        var m = (ShaderMaterial)baseMat.Duplicate();
        BookLit.SetGlow(m, glow, 0.12f);
        _mesh.SetSurfaceOverrideMaterial(part, m);
    }

    // ---------------------------------------------------------------- input

    /// <summary>
    /// Screen rectangle of a part as it is drawn now (the skinned pose of the book's idle animation): the turning sheet's
    /// parts stand upright in the bind pose (no width on screen, so the right page's spells could not be clicked) and only
    /// lie on the right page in the posed mesh. Falls back to the bind pose without a posed mesh.
    /// </summary>
    Rect2? ScreenRect(int part)
    {
        ulong frame = Engine.GetProcessFrames();
        if (_posedFrame != frame) { _posed = PosedRects(); _posedFrame = frame; }
        if (_posed != null && part >= 0 && part < _posed.Length) return _posed[part];
        return BindPoseRect(part);
    }

    Rect2?[]? _posed;
    ulong _posedFrame = ulong.MaxValue;

    Rect2?[]? PosedRects()
    {
        if (_mesh == null || !IsInstanceValid(_mesh) || _mesh.BakeMeshFromCurrentSkeletonPose() is not { } baked) return null;
        var xf = _mesh.GlobalTransform;
        var rects = new Rect2?[baked.GetSurfaceCount()];
        for (int i = 0; i < rects.Length; i++)
        {
            Rect2? r = null;
            foreach (var v in baked.SurfaceGetArrays(i)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                var sp = _cam.UnprojectPosition(xf * v);
                r = r is { } rr ? rr.Expand(sp) : new Rect2(sp, Vector2.Zero);
            }
            rects[i] = r;
        }
        return rects;
    }

    /// <summary>Screen rectangle of a part in its flat, resting (bind pose) position.</summary>
    Rect2? BindPoseRect(int part)
    {
        var (min, max) = Bounds(new[] { part });
        if (min.X > max.X) return null;
        Rect2? r = null;
        foreach (var x in new[] { min.X, max.X })
        foreach (var z in new[] { min.Z, max.Z })
        {
            var s = _cam.UnprojectPosition(new Vector3(x, max.Y, z));
            r = r is { } rr ? rr.Expand(s) : new Rect2(s, Vector2.Zero);
        }
        return r;
    }

    int? PartAt(Vector2 pos, IEnumerable<int> parts) =>
        parts.Where(p => p >= 0).Cast<int?>().FirstOrDefault(p => ScreenRect(p!.Value) is { } r && r.HasPoint(pos));

    /// <summary>input_a2.cfg spellbook_screen: input_previous_page / input_next_page run the Prev / Next handlers
    /// (H5_Game.exe 00686080 / 00686020); input_bookmark_up / _down (00686160) step the bookmark index to (index + 6) mod 7 /
    /// (index + 1) mod 7 (006860c0 / 006860e0) through 00685f60. input_tab (TAB) is not registered by this book (00686160
    /// binds MB_Button_School, Next / Prev, close, mouse buttons, MB_CastSpell, confirm_action, the page and bookmark
    /// keys only), so it does nothing; the orc book (0067e3e0) binds it and the page keys to its two bookmarks.</summary>
    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (_turning || e is not InputEventKey { Pressed: true, Echo: false } k) return;
        // 00686160 also binds the book's close message: the global section's close_window (Esc) closes the book, as
        // the right click and the Close part do. (Esc did nothing: the book stayed up and, being a dialog of the map,
        // kept the map's keys locked.)
        if (Interaction.KeyBindings.Actions(Interaction.KeyBindings.Global, k).Contains("close_window")) { AcceptEvent(); Close(); return; }
        foreach (var a in Interaction.KeyBindings.Actions("spellbook_screen", k))
        {
            if (_orcs)
            {
                int? to = a switch
                {
                    "input_tab" => _bookmark == 0 ? 1 : 0,
                    "input_next_page" when _bookmark == 0 => 1,
                    "input_previous_page" when _bookmark == 1 => 0,
                    _ => null,
                };
                if (to is int bm) { _ = OrcTurn(bm); AcceptEvent(); return; }
                continue;
            }
            if (a == "input_next_page" && _page + 1 < PageCount) { _ = Turn(+1); AcceptEvent(); return; }
            if (a == "input_previous_page" && _page > 0) { _ = Turn(-1); AcceptEvent(); return; }
            if (!_orcs && a is "input_bookmark_up" or "input_bookmark_down")
            {
                SelectBookmark(a == "input_bookmark_up" ? (_bookmark + 6) % 7 : (_bookmark + 1) % 7);
                AcceptEvent();
                return;
            }
        }
    }

    /// <summary>
    /// 00685f60: another bookmark starts at its first spread and the page turns forward when it lies after the current
    /// one, backward otherwise, and the order flag +0x246 is cleared. The same bookmark toggles +0x246 (the reversed level
    /// order of the sort, 00689140) and rebuilds the list without a turn (+0x1c4 = 0), keeping the first-spell index.
    /// </summary>
    void SelectBookmark(int bm)
    {
        if (bm == _bookmark)
        {
            _reverse = !_reverse;
            RefreshPage();
            return;
        }
        _reverse = false;
        int from = _bookmark;
        var old = Spread(_page);
        // +0x190[from] keeps where that bookmark was; the picked one starts at its first spell (00685f60).
        _first[from] = _page * 6;
        _first[bm] = 0;
        _bookmark = bm;
        _ = Turn(bm > from ? +1 : -1, toPage: 0, oldSpread: old);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (_turning) return;
        if (e is InputEventMouseMotion mm)
        {
            var hover = PartAt(mm.Position, SpellParts);
            if (hover != _hoverPart)
            {
                if (_hoverPart is int old && _slots.TryGetValue(old, out var o)) BookLit.SetGlow(o.Mat, null);
                _hoverPart = hover;
                if (hover is int h && _slots.TryGetValue(h, out var s) && s.E is { } he && IsUsable(he))
                {
                    BookLit.SetGlow(s.Mat, _d.Highlight, _d.OverBright * 0.15f);
                }
            }
            return;
        }
        if (e is not InputEventMouseButton { Pressed: true } mb) return;
        AcceptEvent();
        if (mb.ButtonIndex == MouseButton.Right) { Close(); return; }
        if (mb.ButtonIndex != MouseButton.Left) return;
        var pos = mb.Position;
        if (PartAt(pos, new[] { _d.Close }) != null) { Close(); return; }
        if (PartAt(pos, new[] { _d.Next }) != null && _page + 1 < PageCount) { _ = Turn(+1); return; }
        if (PartAt(pos, new[] { _d.Prev }) != null && _page > 0) { _ = Turn(-1); return; }
        if (PartAt(pos, Enumerable.Range(0, 7).Select(BookmarkPart)) is int tab)
        {
            // The MB_Button_School parts (006867c0 / orc 0067e940) carry their bookmark index.
            int bm = Enumerable.Range(0, 7).First(b => BookmarkPart(b) == tab);
            if (_orcs) _ = OrcTurn(bm); else SelectBookmark(bm);
            return;
        }
        if (PartAt(pos, SpellParts) is int slotPart && _slots.TryGetValue(slotPart, out var slot) && slot.E is { } picked && IsUsable(picked))
        {
            if (ImbueChoice)
            {
                Close();
                AbilityChosen?.Invoke(_imbue[picked.Spell]);
                return;
            }
            if (picked.Option == null && picked.Ability!.Ability.StartsWith("IMBUE_ARROW:"))
            {
                // 00542f40: the pick of Imbue Arrow returns false — the book stays open for the spell to imbue.
                ImbueChoice = true;
                RefreshPage();
                return;
            }
            Close();
            if (picked.Option is { } option) Chosen?.Invoke(option);
            else AbilityChosen?.Invoke(picked.Ability!);
        }
    }

    /// <summary>Whether an entry can be picked: while Imbue Arrow is pending only the imbuable spells (0053ded0).</summary>
    bool IsUsable(Entry e) => ImbueChoice ? _imbue.ContainsKey(e.Spell) : e.Usable;

    /// <summary>The parts showing spells at rest: the static pages; for the orc book the side its idle shows (bookmark 0:
    /// PartSpellsFirstPage, 1: PartSpellsSecondPage — the two sides lie over each other on screen).</summary>
    int[] SpellParts => _orcs ? (_bookmark == 0 ? _d.First : _d.Second) : _d.First;

    async Task Turn(int dir, int? toPage = null, Entry?[]? oldSpread = null)
    {
        _turning = true;
        int target = toPage ?? _page + dir;
        // 00685270 during a turn (verified against the model's page parts): PartSpellsFirstPage = static left page
        // (3) + the turning sheet's front (3, resting on the right), PartSpellsSecondPage = the sheet's back (3, lands
        // on the left) + the page under the sheet (3, right). Forward (page01): First = old spread, Second = new;
        // backward (page02, the sheet comes back from the left): First = new, Second = old.
        var (old, neu) = (oldSpread ?? Spread(_page), Spread(target));
        var kind = dir > 0 ? "page01" : "page02";
        if (dir > 0)
        {
            if (oldSpread != null) FillSet(_d.First, old);
            FillSet(_d.Second, neu);
        }
        else FillSet(_d.Second, old);
        if (_book.Has(kind)) _book.Play(kind);
        if (dir < 0) FillSet(_d.First, neu);
        if (_book.Has(kind)) await ToSignal(_book.Player, AnimationMixer.SignalName.AnimationFinished);
        _page = target;
        // Back at rest the static pages show the new spread; reuse the rendered pages instead of rendering again.
        if (dir > 0)
            for (int i = 0; i < _d.First.Length && i < _d.Second.Length; i++)
                if (_slots.TryGetValue(_d.Second[i], out var from) && _slots.TryGetValue(_d.First[i], out var to))
                {
                    BookLit.SetTexture(to.Mat, BookLit.Texture(from.Mat));
                    _slots[_d.First[i]] = (from.E, to.Mat);
                }
        // The sheet keeps its faces: idle00 blends in from the turn's last pose, where they are still visible.
        RefreshMarks();
        if (_book.Has(IdleKind)) _book.Play(IdleKind, loop: true);
        _turning = false;
    }

    public void Close()
    {
        // 00683040 (+0x244 set): the bookmark and the first-spell indices go back to the hero (CSetHeroPageCmd).
        if (_keepPage && !_orcs)
        {
            _first[_bookmark] = _page * 6;
            PageSaved?.Invoke(_bookmark, (int[])_first.Clone());
        }
        Closed?.Invoke();
        QueueFree();
    }
}
