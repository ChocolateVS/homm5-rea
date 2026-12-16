using Godot;
using H5Reborn.Options;
using H5Reborn.Save;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The Save Combat dialog (UI/SaveCombat, 007b1ce0 → 007b23a0), opened by the results screen's ReplaySave (00581259)
/// and the replay screen's Save Replay: "File name" edit line, "Combat description" edit box, OK / Cancel. OK or Enter
/// (007b1750) keeps the description, needs a non-empty valid name, asks saveload_resave when the name is taken, then
/// writes (007b16d0 → 00823840) and closes.
/// </summary>
public static class SaveCombatDialog
{
    public static void Open(Control parent, H5.Combat.CombatReplay? replay = null, Action? saved = null)
    {
        // Centred over a modal blocker, like the stock boxes (UI/SaveCombat/Main is a window, not a screen).
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.35f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Stop, Name = "SaveCombat" };
        var dlg = new UiScreen("UI/SaveCombat/Main.(WindowSimple).xdb");
        var size = new Vector2(dlg.Root.Rect.W, dlg.Root.Rect.H);
        dlg.AnchorRight = 0;
        dlg.AnchorBottom = 0;
        dlg.Size = size;
        dim.AddChild(dlg);
        parent.AddChild(dim);
        void Center() => dlg.Position = ((dim.Size - size * dlg.UiScale) * 0.5f).Floor();
        dim.Resized += Center;
        Callable.From(Center).CallDeferred();
        var name = FindEdit(dlg, "file_name");
        var description = FindEdit(dlg, "description");
        // 007b1d10: file_name is not set (the xdb's text is empty); description is the container's (GetDescription
        // 00c56f30, saver +0x98: empty, then the last one entered, SetDescription 00c59510 on OK).
        var source = replay ?? CombatReplays.Current?.Replay;
        if (description != null && source != null) description.Value = source.Description;
        void Close() => dim.QueueFree();
        void Ok()
        {
            var text = name?.Value.Trim() ?? "";
            if (text.Length == 0 || text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;   // 00483640
            void Write()
            {
                CombatReplays.Save(text, description?.Value ?? "", replay);
                Close();
                saved?.Invoke();
            }
            if (CombatReplays.FileOf(text) != null)
                MessageBoxes.YesNo(dlg, SaveManager.Text("UI/Common/saveload_resave_header.txt", "Save"),
                    SaveManager.Text("UI/Common/saveload_resave.txt", "Do you want to rewrite current save?"), yes => { if (yes) Write(); });
            else Write();
        }
        dlg.Bus.On("enter", Ok);   // OK sends "enter" (UI/SaveCombat/OK)
        dlg.Bus.On("cancel", Close);
        if (name != null) name.Submitted += _ => Ok();
        // ok_button starts disabled (UI/SaveCombat/OK); it is on while the name is not empty (007b1750 needs one).
        void UpdateOk() { if (dlg.Find("ok_button") is { } ok) ok.Enabled = (name?.Value.Trim().Length ?? 0) > 0; }
        if (name != null) name.Changed += _ => UpdateOk();
        UpdateOk();
        name?.GrabFocus();
    }

    /// <summary>The edit line under <paramref name="part"/> (the description's WindowEditBox is edited as a line here).</summary>
    static UiEditLine? FindEdit(UiScreen dlg, string part)
    {
        var root = dlg.Find(part);
        if (root == null) return null;
        if (root is UiEditLine e) return e;
        foreach (var n in root.FindChildren("*", "", true, false))
            if (n is UiEditLine line) return line;
        if (root.FindChildren("*", "", true, false).OfType<UiNode>().FirstOrDefault(n => n.Window.Type == "WindowEditBox") is { } box)
        {
            var edit = new UiEditLine(box.Window) { Size = box.Size, Screen = dlg };
            box.AddChild(edit);
            return edit;
        }
        return null;
    }
}
