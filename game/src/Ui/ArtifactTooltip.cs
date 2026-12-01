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
/// GAP: the artifact-set lines (ARTIFACTS_SET_TOOLTIP_*, set name / counts / members / per-count descriptions).
/// </summary>
public static class ArtifactTooltip
{
    public static (string Title, string Info) Texts(string artifact, ArtifactInstance? inst)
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
        var info = desc.Length > 0 ? (UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "<value=object_info>")
            .Replace("<value=object_info>", desc).Replace("<value=visited_text>", "") : "";
        return (title, info);
    }

    static string Esc(string s) => s.Replace('<', '‹').Replace('>', '›');

    /// <summary>The clicking tooltip creator (006b7a90): the window shows while the right button is held on <paramref name="node"/>.</summary>
    public static void Attach(Control node, Func<(string? Artifact, ArtifactInstance? Inst)> what, Func<float> uiScale)
    {
        Control? shown = null;
        void Clear() { shown?.QueueFree(); shown = null; }
        node.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Right } mb) return;
            Clear();
            if (!mb.Pressed) return;
            var (id, inst) = what();
            if (id == null) return;
            var (title, info) = Texts(id, inst);
            // Above the screen that owns the window (dialogs live in their own canvas layer).
            Node host = node.GetCanvasLayerNode() is { } layer ? layer : node.GetTree().Root;
            shown = Interaction.AdvTooltip.CommonObjectWindow(title, info, uiScale());
            shown.ZIndex = 100;
            shown.TopLevel = true;
            host.AddChild(shown);
            var vp = host.GetViewport().GetVisibleRect().Size;
            var at = node.GetGlobalTransformWithCanvas() * mb.Position + new Vector2(16, 16);
            var size = shown.CustomMinimumSize;
            at.X = Math.Max(0, Math.Min(at.X, vp.X - size.X));
            at.Y = Math.Max(0, Math.Min(at.Y, vp.Y - size.Y));
            shown.Position = at;
        };
        node.MouseExited += Clear;
        node.TreeExiting += Clear;
    }
}
