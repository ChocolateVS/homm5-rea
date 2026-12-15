using Godot;
using H5.Adventure.State;
using H5Reborn.Adventure;

namespace H5Reborn.Ui;

/// <summary>
/// The artifact tooltip record (00ca6f70, an SObjCommonTooltip): name = the RPGRoot ARTIFACT_NAME_MINOR / _MAJOR / _RELIC
/// template (artifact class +0x24: 0 minor, 1 major, 2 / 3 relic; 00ca67b0) with name = the artifact's name; description =
/// the artifact's description with spell_name (and for the wand charges_cur / charges_max) of the carried instance for
/// the wand (type 3), the scroll (0x34) and the rune of flame (0x56) (00ca6d90). It is drawn in ADV_OBJ_TOOLTIP_WND_ID
/// like a map object's (Name, then TOOLTIP_COMMON_OBJ_INFO_TEXT with object_info = the description, 005f8ca0).
/// The hero screen gives each filled artifact window a clicking tooltip creator (006bea10: window vf 0x74 ←
/// 006b7c80 = NUI::CClickingTooltipCreator 006b7a90): shown while the right button is held on the window.
/// The record's third text (+0x24, drawn by 005f8ca0 as TOOLTIP_VISITED_TEXT visited = it after the description) holds
/// the artifact-set lines, see <see cref="SetText"/>.
/// </summary>
public static class ArtifactTooltip
{
    /// <param name="setHero">The hero whose set tracker (hero vf 0x32c, +0x24c) and class (vf 0x258) feed the set lines;
    /// null = no set manager in the tooltip context (006c2140 fills it only for a hero of the local player), no set lines.</param>
    /// <param name="worldSets">The set manager without a hero (the map artifact's 004ed5c0: the viewing player's world
    /// vf 0x1e8, an empty tracker): the set lines as for a hero carrying no piece.</param>
    public static (string Title, string Info) Texts(string artifact, ArtifactInstance? inst, HeroState? setHero = null, bool worldSets = false)
    {
        var db = Game.Instance.Db;
        var a = db.Artifacts.GetValueOrDefault(artifact);
        var name = a is { Name.Length: > 0 } ? a.Name : artifact;
        var desc = a?.Description ?? "";
        // 00ca6d90's values (spell_name, charges_cur / charges_max) fill the whole record, name included ("Wand of …").
        if (inst?.Spell is { } sp && H5.Adventure.Engine.Adventure.HasInstanceSpell(artifact))
        {
            var spell = db.Spells.TryGetValue(sp, out var sd) && sd.Name.Length > 0 ? sd.Name : sp;
            string Fill(string t)
            {
                t = t.Replace("<value=spell_name>", spell);
                if (artifact == H5.Adventure.Engine.Adventure.WandArtifact)
                    t = t.Replace("<value=charges_cur>", inst.Charges.ToString()).Replace("<value=charges_max>", inst.MaxCharges.ToString());
                return t;
            }
            name = Fill(name);
            desc = Fill(desc);
        }
        var template = (a?.Type) switch
        {
            "ARTF_CLASS_MINOR" => AdvTexts.Rpg("ARTIFACT_NAME_MINOR"),
            "ARTF_CLASS_MAJOR" => AdvTexts.Rpg("ARTIFACT_NAME_MAJOR"),
            "ARTF_CLASS_RELIC" or "ARTF_CLASS_GRAIL" => AdvTexts.Rpg("ARTIFACT_NAME_RELIC"),
            _ => "",
        };
        if (template.Length > 0) name = template.Replace("<value=name>", Esc(name));
        else name = Esc(name);
        var title = (UiResources.Instance.Text("UI/Tooltips/CommonAdvObjTooltip/name.txt") ?? "").Replace("<value=name>", name);
        var sets = setHero != null || worldSets ? SetText(artifact, setHero) : "";

        // 005f8ca0: visited_text = TOOLTIP_VISITED_TEXT (visited = the record's +0x24) when that text is not empty.
        var visited = sets.Length > 0 ? (UiGameRoot.Text("TOOLTIP_VISITED_TEXT") ?? "<value=visited>").Replace("<value=visited>", sets) : "";
        var info = desc.Length > 0 || visited.Length > 0 ? (UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "<value=object_info>")
            .Replace("<value=object_info>", desc).Replace("<value=visited_text>", visited) : "";
        return (title, info);
    }

    /// <summary>
    /// The set lines of 00ca6f70 (into record +0x24), for every set holding the artifact (set manager vf 0x10, the world's
    /// +0x194 manager, vtable 00e7aaf0), in set order:
    /// <list type="bullet">
    /// <item>combined = tracker 00b09fd0(set, 1) (the pieces that combine), carried = 00b09fd0(set, 0) (all three tracker lists).</item>
    /// <item>ARTIFACTS_SET_TOOLTIP_HEADER: set_name (vf 0x14), place_for_counts = _HEADER_COUNTS (combined_items_count,
    /// total_items_count = the set's member count, vf 8) when combined &gt; 0, set_comment = _HEADER_COMMENT_HAVE_UNEQUIPPED
    /// when carried &gt; combined.</item>
    /// <item>first set only, when carried &gt; 0: _HEADER_BR once, then per member (vf 0xc, data order) _ITEM_PRESENT when its
    /// index is in the combined list (00b0a050), else _ITEM_ABSENT, set_item_name = the artifact's name (_ITEM_ERROR for
    /// an unknown id).</item>
    /// <item>ARTIFACTS_SET_TOOLTIP_DESC (description), after _HEADER_BR if not added yet: combined &gt; 0 → the combined
    /// description of min(combined, n) pieces (vf 0x1c = 00b09d70) then the hero class bonus of that count when its class
    /// is the hero's (vf 0x24 = 00b09e30); combined = 0 → the set description (vf 0x18).</item>
    /// </list>
    /// The tracker (00b0a2a0): a worn piece that combines at put-on (a backpack piece that combines in the backpack) goes to
    /// the combined list unless its member index is there already; every other carried piece goes to the other lists.
    /// </summary>
    /// A null <paramref name="hero"/> is the empty tracker of 004ed5c0's record (00ca8340): no piece carried, no class.
    public static string SetText(string artifact, HeroState? hero)
    {
        var db = Game.Instance.Db;
        // 00bcb8a0: the RPGRoot text as stored (HEADER_COUNTS starts with a space).
        string Rpg(string id) => AdvTexts.RpgPath(id) is { Length: > 0 } path ? (UiResources.Instance.Text(path) ?? "").TrimEnd('\r', '\n') : "";
        var sb = new System.Text.StringBuilder();
        bool first = true;
        foreach (var set in db.ArtifactSetDefs)
        {
            if (!set.Members.Any(m => m.Artifact == artifact)) continue;
            var combinedIdx = new List<int>();
            int carried = 0;
            void Track(string a, bool worn)
            {
                for (int k = 0; k < set.Members.Count; k++)
                {
                    if (set.Members[k].Artifact != a) continue;
                    carried++;
                    if ((worn ? set.Members[k].CombinesAtPuton : set.Members[k].CombinesAtBackpack) && !combinedIdx.Contains(k)) combinedIdx.Add(k);
                    return;
                }
            }
            if (hero != null)
            {
                foreach (var a in hero.Artifacts) Track(a, true);
                foreach (var a in hero.Backpack) Track(a, false);
            }
            int combined = combinedIdx.Count;
            var header = Rpg("ARTIFACTS_SET_TOOLTIP_HEADER").Replace("<value=set_name>", set.Name)
                .Replace("<value=place_for_counts>", combined > 0 ? Rpg("ARTIFACTS_SET_TOOLTIP_HEADER_COUNTS")
                    .Replace("<value=combined_items_count>", combined.ToString())
                    .Replace("<value=total_items_count>", set.Members.Count.ToString()) : "")
                .Replace("<value=set_comment>", carried > combined ? Rpg("ARTIFACTS_SET_TOOLTIP_HEADER_COMMENT_HAVE_UNEQUIPPED") : "");
            sb.Append(header);
            bool br = false;
            var brText = Rpg("ARTIFACTS_SET_TOOLTIP_HEADER_BR");
            if (first && carried > 0)
                for (int k = 0; k < set.Members.Count; k++)
                {
                    var m = set.Members[k].Artifact;
                    var name = db.Artifacts.TryGetValue(m, out var md) ? md.Name : Rpg("ARTIFACTS_SET_TOOLTIP_ITEM_ERROR");
                    var line = Rpg(combinedIdx.Contains(k) ? "ARTIFACTS_SET_TOOLTIP_ITEM_PRESENT" : "ARTIFACTS_SET_TOOLTIP_ITEM_ABSENT")
                        .Replace("<value=set_item_name>", name);
                    if (!br) { sb.Append(brText); br = true; }
                    sb.Append(line);
                }
            var descT = Rpg("ARTIFACTS_SET_TOOLTIP_DESC");
            void Desc(string d, bool setFlag)
            {
                if (d.Length == 0) return;
                if (!br) { sb.Append(brText); br = setFlag; }
                sb.Append(descT.Replace("<value=description>", d));
            }
            if (combined > 0)
            {
                int n = Math.Min(combined, set.CombinedDescriptions.Count);
                Desc(n > 0 ? set.CombinedDescriptions[n - 1] : "", true);
                int c = Math.Min(combined, set.ClassBonuses.Count);
                Desc(c > 0 && set.ClassBonuses[c - 1].HeroClass == hero?.Class ? set.ClassBonuses[c - 1].Text : "", false);
            }
            else Desc(set.Description, false);
            first = false;
        }
        return sb.ToString();
    }

    static string Esc(string s) => s.Replace('<', '‹').Replace('>', '›');

    /// <summary>The clicking tooltip creator (006b7a90): the window shows while the right button is held on <paramref name="node"/>.</summary>
    public static void Attach(Control node, Func<(string? Artifact, ArtifactInstance? Inst, HeroState? SetHero)> what, Func<float> uiScale)
    {
        Control? shown = null;
        void Clear() { shown?.QueueFree(); shown = null; }
        node.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
            Clear();
            if (!mb.Pressed) return;
            var (id, inst, setHero) = what();
            if (id == null) return;
            var (title, info) = Texts(id, inst, setHero);
            // Above the screen that owns the window (dialogs live in their own canvas layer).
            Node host = node.GetCanvasLayerNode() is { } layer ? layer : node.GetTree().Root;
            shown = Interaction.AdvTooltip.CommonObjectWindow(title, info, uiScale());
            shown.ZIndex = 100;
            shown.TopLevel = true;
            host.AddChild(shown);
            // Placed by the manager from the slot window's rect (006b7630 → 00885cb0), see TooltipManager.PlaceByWindow.
            shown.Position = TooltipManager.PlaceByWindow(node, shown.CustomMinimumSize, node.GetGlobalTransformWithCanvas() * mb.Position, uiScale());
        };
        node.MouseExited += Clear;
        node.TreeExiting += Clear;
    }
}
