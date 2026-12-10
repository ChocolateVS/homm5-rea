using Godot;
using H5.Adventure.State;
using H5.Core.Ui;
using H5.Core.Xdb;

namespace H5Reborn.Ui;

/// <summary>
/// The hero skill tooltip (NWorld::SHeroSkillTooltip 00a33960, filled into UI/Tooltips/HeroSkills by 005fdd50) shown
/// by a clicking tooltip creator (NUI::CClickingTooltipCreator 006b7a90): pressing the right button on the
/// window shows it, releasing hides it. The level-up box attaches one to each offered skill/perk (006a8f50).
/// Content: Name = the skill name at its mastery (value "name"), Description = its description (value
/// "description"), then for a skill "Allows to learn abilities:" (related text SkillText) with the perks based on
/// it, for a perk "Provided by:" (AbilityText) with its prerequisites for the hero's class, or its basic skill
/// when there are none. Each list entry is the Skill template: icon + name, formatted Learned / NotLearned by
/// whether the hero has it (param_4 vfunc +0x174).
/// Placement: <see cref="TooltipManager.PlaceByWindow"/> (the creator's anchor is the window it is attached to).
/// GAP: rows are not re-centred under the list; the width for a list narrower than the Name row is ours.
/// </summary>
public static class HeroSkillTooltip
{
    const string Window = "UI/Tooltips/HeroSkills/HeroSkills.(WindowGathering).xdb";
    const string SkillsTable = "GameMechanics/RefTables/Skills.xdb";

    /// <summary>Shows the tooltip for <paramref name="skillId"/> while the right button is held on <paramref name="node"/>.</summary>
    public static void Attach(Control node, Func<(string SkillId, int Level, HeroState Hero)> what)
    {
        Control? shown = null;
        node.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
            shown?.QueueFree();
            shown = null;
            if (!mb.Pressed) return;
            var (id, level, hero) = what();
            var host = node.GetTree().Root;
            shown = Build(id, level, hero, node, node.GetGlobalTransformWithCanvas() * mb.Position);
            host.AddChild(shown);
        };
        node.MouseExited += () => { shown?.QueueFree(); shown = null; };
        node.TreeExiting += () => { shown?.QueueFree(); shown = null; };
    }

    static System.Xml.Linq.XElement? Item(string id) =>
        Game.Instance.Xdb.Load(SkillsTable).Root?.Element("objects")?.Elements("Item").FirstOrDefault(i => (string?)i.Element("ID") == id)?.Element("obj");

    static string Text(string id, string field, int level)
    {
        var items = Item(id)?.Element(field)?.Elements("Item").ToList();
        if (items is not { Count: > 0 }) return "";
        var href = (string?)items[Math.Clamp(level - 1, 0, items.Count - 1)].Attribute("href");
        return UiResources.Instance.Text(href) ?? "";
    }

    /// <summary>The list under the description (00a33960).</summary>
    static List<string> Related(string id, HeroState hero)
    {
        var db = Game.Instance.Db;
        if (!db.Skills.TryGetValue(id, out var def)) return new();
        // A skill: 00876150 → 008767a0 walks the skill table in order and keeps every perk (+0x48 ≠ 0) whose basic skill
        // (+0x5c) is this one and whose type passes 008764a0: SKILLTYPE_STANDART_PERK (1) or SKILLTYPE_CLASS_PERK (3).
        if (!def.IsPerk)
            return db.Skills.Values.Where(s => s.SkillType is "SKILLTYPE_STANDART_PERK" or "SKILLTYPE_CLASS_PERK" && s.BasicSkillId == id)
                .Select(s => s.Id).ToList();
        // A perk: a standard (type 1) or class (type 3) perk, or one with no prerequisite lists at all (+0x60..+0x64
        // empty), is provided by its basic skill alone; a special / unique one by the prerequisites listed for the
        // hero's class (hero vf 600), and by nothing when that class has no list.
        var lists = Item(id)?.Element("SkillPrerequisites")?.Elements("Item").ToList();
        if (def.SkillType is "SKILLTYPE_STANDART_PERK" or "SKILLTYPE_CLASS_PERK" || lists is not { Count: > 0 })
            return def.BasicSkillId is { Length: > 0 } b && b != "HERO_SKILL_NONE" ? new() { b } : new();
        return lists.FirstOrDefault(i => (string?)i.Element("Class") == hero.Class)?.Element("dependenciesIDs")?.Elements("Item")
            .Select(i => i.Value.Trim()).Where(v => v.Length > 0).ToList() ?? new();
    }

    static UiNode? Child(UiScreen screen, UiNode row, string name) =>
        row.Window.Find(name) is { } w ? screen.NodeOf(w) : null;

    static bool Has(HeroState hero, string id) =>
        hero.Skills.Any(s => s.SkillId == id) || hero.Perks.Contains(id);

    static Control Build(string id, int level, HeroState hero, Control source, Vector2 mouse)
    {
        var screen = new UiScreen(Window) { MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 100 };
        // The gathering has no size of its own (data Size 0, margins 0 / 0 / 12 / 12): its arrange (00ac0690) takes the
        // widest shown child by the child's data Placement Size (the generic size getter 00a4dda0 reads +0xa4 / +0xa8,
        // not a laid-out rect) — Name's 230, or the SkillList's own arranged width (three entries: 3·100 + 13 + 13 +
        // 2·2 = 330). With fewer than three entries the window is therefore 230 wide; nothing adds Name's margins.
        bool perk = Game.Instance.Db.Skills.TryGetValue(id, out var def) && def.IsPerk;
        screen.Find("Name")?.SetValue("name", Adventure.AdvDialogs.SkillName(id, level));
        screen.Find("Description")?.SetValue("description", Text(id, "DescriptionFileRef", level));
        var related = Related(id, hero);
        var header = screen.Find("Allows_Provided");
        string? Rel(string key) => screen.Root.RelatedTexts.TryGetValue(key, out var p) ? UiResources.Instance.Text(p) : null;
        if (related.Count == 0) header?.SetText("");
        else header?.SetValue("text", Rel(perk ? "AbilityText" : "SkillText") ?? "");
        if (screen.Find("SkillList") is { } list && list.Window.Children.FirstOrDefault() is { } template)
        {
            screen.NodeOf(template)!.Visible = false;
            template.Visible = false;
            foreach (var r in related)
            {
                var row = screen.Instantiate(template, list.Window, Int2.Zero);
                // Each entry carries the hero's mastery of it (vf 0x174: with the Pendant of Mastery's level).
                int lvl = Game.Instance.Db.Skills.TryGetValue(r, out var rd) && rd.IsPerk ? 1
                    : Math.Max(1, H5.Adventure.Engine.Adventure.EffectiveMastery(hero, r));
                if (Child(screen, row, "Name") is { } name)
                {
                    name.SetValue("format", Rel(Has(hero, r) ? "Learned" : "NotLearned") ?? "");
                    name.SetValue("name", Adventure.AdvDialogs.SkillName(r, lvl));
                }
                if (Child(screen, row, "Icon") is { } icon && Adventure.AdvDialogs.SkillIcon(r, lvl) is { } tex)
                    icon.AddChild(new TextureRect
                    {
                        Texture = tex, AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore,
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                    });
            }
        }
        // Placed by the manager from the source window's rect (006b7630 → 00885cb0), see TooltipManager.PlaceByWindow.
        screen.Modulate = new Color(1, 1, 1, 0);
        screen.Ready += () => Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(source) || !source.IsInsideTree()) return;
            var root = screen.Root.Rect;
            float s = screen.UiScale;
            screen.Position = TooltipManager.PlaceByWindow(source, new Vector2(root.W, root.H) * s, mouse, s) - new Vector2(root.X, root.Y) * s;
            screen.Modulate = Colors.White;
        }).CallDeferred();
        return screen;
    }
}
