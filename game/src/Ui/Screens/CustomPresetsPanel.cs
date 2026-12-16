using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;
using H5.Core.Data;

namespace H5Reborn.Ui.Screens;

/// <summary>
/// The custom-presets panel of the duel create and wait screens (UI/MPCreate/Options/ComboBox/CustomPresetsPanel:
/// custom_presets_btn, ComboBox with its ComboBoxDisabled cover, DescView), built by 0072e280 (object 0072e8b0,
/// vtable 00e3b4b4). The combo lists UIGameRoot DuelPresetsPrices (PresetsPrices.(DuelPresetsPrices).xdb, 00730540):
/// one entry per price row (0072dea0), text preset_combo_value_format with min_cost / max_cost, max_cost =
/// preset_combo_value_infinite when negative; the first entry is selected when there are any. The button's state 0
/// (Check) means on (0072dbd0: on = state != 1; 0072dbf0 sets state = on ? 0 : 1); the combo is enabled only while the
/// panel is enabled and the button on, else ComboBoxDisabled covers it (0072dcf0); 0072dc20 enables / disables the
/// button and the combo together. The range read for the game (00744090 / the create handler at 0072fe5f → 0072ddf0) is
/// the selected entry's (min, max) when on, else (0, 0); the wait screen shows a non-zero range as on with the entry
/// whose (min, max) match (00744470 / 007447f0 → 0072de40). Ours keeps the range in the room settings as
/// "preset_price": [min, max] (absent = (0, 0)).
/// </summary>
public sealed class CustomPresetsPanel
{
    public const string PricesFile = "PresetsPrices.(DuelPresetsPrices).xdb";
    public const string SettingsKey = "preset_price";

    readonly UiNode? _button, _cover;
    readonly UiComboBox? _combo;
    bool _enabled = true;
    public IReadOnlyList<(int Min, int Max)> Prices { get; }
    /// <summary>The button was toggled or another price picked (by the user).</summary>
    public event Action? Changed;

    public CustomPresetsPanel(UiScreen screen, string panel)
    {
        Prices = LoadPrices();
        _button = screen.Find(panel + "/custom_presets_btn");
        _combo = screen.Find(panel + "/ComboBox") as UiComboBox;
        _cover = screen.Find(panel + "/ComboBox/ComboBoxDisabled");
        if (_combo != null)
        {
            _combo.SetItems(Prices.Select(p => Format(p.Min, p.Max)), Prices.Count > 0 ? 0 : -1);
            _combo.SelectionChanged += _ => Changed?.Invoke();
        }
        if (_button != null) _button.Clicked += _ => { Refresh(); Changed?.Invoke(); };
        Refresh();
    }

    public static List<(int Min, int Max)> LoadPrices()
    {
        var list = new List<(int, int)>();
        if (!Game.Instance.Fs.Exists(PricesFile) || Game.Instance.Xdb.Load(PricesFile).Root is not { } root) return list;
        foreach (var item in root.Element("prices")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            list.Add(((int?)item.Element("MinPrice") ?? 0, (int?)item.Element("MaxPrice") ?? 0));
        return list;
    }

    /// <summary>0072dea0: preset_combo_value_format with min_cost and max_cost (preset_combo_value_infinite below 0).</summary>
    public static string Format(int min, int max)
    {
        var fmt = UiGameRoot.Text("preset_combo_value_format") ?? "<value=min_cost> - <value=max_cost>";
        var inf = UiGameRoot.Text("preset_combo_value_infinite") ?? "+ inf";
        return fmt.Replace("<value=min_cost>", min.ToString()).Replace("<value=max_cost>", max < 0 ? inf : max.ToString()).Trim();
    }

    public bool On => _button != null && _button.State != 1;

    /// <summary>The range the game gets: the selected entry's when on, else (0, 0).</summary>
    public (int Min, int Max) Range =>
        On && _combo != null && _combo.Selected >= 0 && _combo.Selected < Prices.Count ? Prices[_combo.Selected] : (0, 0);

    /// <summary>0072dc20: the button and the combo enabled together (the host only on the wait screen).</summary>
    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; if (_button != null) _button.Enabled = value; Refresh(); }
    }

    /// <summary>00744470: a non-zero range turns the button on and selects the matching entry (0072de40); (0, 0) turns it off.</summary>
    public void Show((int Min, int Max) range)
    {
        bool on = range != (0, 0);
        _button?.SetState(on ? 0 : 1);
        if (on && _combo != null)
            for (int i = 0; i < Prices.Count; i++)
                if (Prices[i] == range) { if (_combo.Selected != i) _combo.Select(i, notify: false); break; }
        Refresh();
    }

    /// <summary>0072dcf0: the combo enabled iff the panel is enabled and the button on; ComboBoxDisabled shown otherwise.</summary>
    void Refresh()
    {
        bool live = _enabled && On;
        if (_combo != null) _combo.Enabled = live;
        if (_cover != null) _cover.Visible = !live;
    }

    public static (int Min, int Max) RangeOf(JsonObject? settings) =>
        settings?[SettingsKey] is JsonArray { Count: 2 } a && a[0] is JsonValue x && x.TryGetValue<int>(out var min)
            && a[1] is JsonValue y && y.TryGetValue<int>(out var max) ? (min, max) : (0, 0);

    public static void Store(JsonObject settings, (int Min, int Max) range)
    {
        if (range == (0, 0)) settings.Remove(SettingsKey);
        else settings[SettingsKey] = new JsonArray(range.Min, range.Max);
    }
}
