using Godot;
using H5.Core.Data;
using H5.Core.Xdb;

namespace H5Reborn.Ui
{
    /// <summary>
    /// NWorld::SSpellTooltip (0x8c bytes, vtable 00e30b2c, ctor 00680710 with the spell id at +0xc): +0x10 the prediction
    /// text, +0x1c its text parameters, +0x34 rune cost shown, +0x38..+0x50 the cost (7 resources), +0x54 owned shown,
    /// +0x58..+0x70 the owner's resources at the costed kinds (0 elsewhere), +0x74 / +0x80 our / enemy affections.
    /// </summary>
    /// <param name="Spell">The spell id (record +0xc).</param>
    /// <param name="Prediction">Record +0x10 (with the <c>&lt;value=…&gt;</c> parameters of +0x1c already filled).</param>
    /// <param name="Cost">+0x34 / +0x38: the rune cost, null when not shown.</param>
    /// <param name="Owned">+0x54 / +0x58: the owner's amounts of the costed resources, null when not shown.</param>
    public sealed record SpellTooltipRecord(string Spell, string Prediction = "", Resources? Cost = null, Resources? Owned = null,
        string OurAffections = "", string EnemyAffections = "");

    /// <summary>
    /// The spell tooltip as a clicking tooltip: the record builders and CTooltipConvertFun&lt;NWorld::SSpellTooltip&gt;
    /// (registered 00dad830; vf 0x1c 005fe740 checks the record's type, 005fe770, and calls 005fe620), which makes a
    /// CSpellTooltipInfo (0xb4, ctor 005fe7c0, vtable 00e29204) and draws it with the map objects' common window 005f87c0
    /// (<see cref="Interaction.AdvTooltip.SpellWindow"/>).
    /// </summary>
    public static class SpellTooltip
    {
        /// <summary>
        /// 00865060(owner, entry) with no owner — what every UI site passes (ECX = 0: mage guild 0063009b, Arcane Library
        /// 007baf6c, walker's hut 007bf8a2, creature spell bar 0057b276; entry = {0, spell, 0, 0, 0}): the prediction stays
        /// empty (00864e80 needs the owner: Dark Ritual's SpellBookPredictions[0] with extra_mana = 2 × level for a
        /// HERO_SPEC_DARK_ACOLYTE owner, 00864800), +0x34 = a runic spell (00a345b0: school +0x88 == 5) whose sSpellCost
        /// (spell +0xac, 009d0330) is not empty (009d04a0), and +0x54 stays 0 (it needs the owner's player, vf 0 → vf 0xd8).
        /// </summary>
        public static SpellTooltipRecord? Record(string? spellId)
        {
            if (spellId == null || Game.Instance.Db.Spell(spellId) is not { } sp) return null;
            var cost = sp.School == "MAGIC_SCHOOL_RUNIC" && sp.ResourceCost is { } c && Amounts(c).Any(x => x != 0) ? c : null;
            return new SpellTooltipRecord(spellId, Cost: cost);
        }

        /// <summary>The 7 amounts in resource order (Wood, Ore, Mercury, Crystal, Sulfur, Gem, Gold).</summary>
        public static int[] Amounts(Resources r) => new[] { r.Wood, r.Ore, r.Mercury, r.Crystal, r.Sulfur, r.Gem, r.Gold };

        /// <summary>Gives <paramref name="node"/> the spell's clicking tooltip (006b7c80 → window vf 0x74); null = none.</summary>
        public static void Set(Control node, System.Func<SpellTooltipRecord?> record) =>
            ClickingTooltip.SetPaged(node, full => record() is { } r ? Interaction.AdvTooltip.SpellWindow(r, full) : null);
    }
}

namespace H5Reborn.Interaction
{
    using H5Reborn.Town;
    using H5Reborn.Ui;

    public partial class AdvTooltip
    {
        /// <summary>
        /// CSpellTooltipInfo (005fe7c0 from 005fe620: +0x10 name = 00a34d00 (spell +0x44), +0x1c description = 00a34d30
        /// (+0x50), +0x28 = record +0x10, +0x38 = record +0x1c's parameters, +0x4c..+0x8b = record +0x34..+0x73, +0x8c /
        /// +0x98 = record +0x74 / +0x80) in ADV_OBJ_TOOLTIP_WND_ID through 005f87c0. Its vtable 00e29204 answers no to
        /// every page-gated window (Attributes vf 0x24, danger vf 0x34, ArmyWnd vf 0x38 = 0 (00412b40); favored enemy vf
        /// 0x48, ghosts vf 0x4c = 0 (00c98940)), so the short and the full page are the same window and no More icon:
        /// Info (005f6680) — Name = name.txt with name = vf 0 (+0x10); HeroFace (vf 0x10 = 0) and OwnedBy (vf 8 = 0)
        /// hidden; ObjectInfo always (vf 0x18 = 1), filled by vf 0x1c = 005fe990: TOOLTIP_COMMON_OBJ_INFO_TEXT with only
        /// object_info = the description (visited_text unset). additional_info (005f78c0, shown by vf 0x50 = 005fead0,
        /// which returns 1): SPELL_PREDICTION_TEXT with spell_prediction = +0x28 and, when either affection list is not
        /// empty, affections = SPELL_AFFECTIONS_TEXT (our_affections +0x8c, enemy_affections +0x98), plus the +0x38
        /// parameters. 005f77e0 (vf 0xc = 005fe930 → the +8 interface, whose vf 0 gives +0x4c): SpellDamage hidden,
        /// Resources_01 (RuneMagic/Resources) shown with +0x4c and filled from +0x50, Resources_02 (DoubleResources) with
        /// +0x6c from +0x70 (005f7620 → 005f7370).
        /// </summary>
        public static Control SpellWindow(SpellTooltipRecord r, bool full)
        {
            _ = full;   // 005f87c0's page: nothing of this record depends on it (see above)
            var sp = Game.Instance.Db.Spell(r.Spell);
            string name = sp?.Name ?? r.Spell, desc = sp?.Description ?? "";
            var w = new StockWindow(Common + "MainWnd.(WindowGathering).xdb");
            w.Show("Info", true);
            w.Value("Info/Name", "name", Esc(name.Trim()));
            w.Show("Info/HeroFace", false);
            w.Show("Info/OwnedBy", false);
            w.Show("Info/ObjectInfo", true);
            w.Find("Info/ObjectInfo")?.SetText(Fill(UiGameRoot.Text("TOOLTIP_COMMON_OBJ_INFO_TEXT") ?? "", ("object_info", desc.Trim()), ("visited_text", "")));
            string affections = r.OurAffections.Length > 0 || r.EnemyAffections.Length > 0
                ? Fill(UiGameRoot.Text("SPELL_AFFECTIONS_TEXT") ?? "", ("our_affections", r.OurAffections), ("enemy_affections", r.EnemyAffections))
                : "";
            w.Show("additional_info", true);
            w.Find("additional_info")?.SetText(Fill(UiGameRoot.Text("SPELL_PREDICTION_TEXT") ?? "", ("spell_prediction", r.Prediction), ("affections", affections)));
            w.Show("SpellDamage", false);
            w.Show("Resources_01", r.Cost != null);
            if (r.Cost != null) FillRuneResources(w, "Resources_01", SpellTooltip.Amounts(r.Cost));
            w.Show("Resources_02", r.Owned != null);
            if (r.Owned != null) FillRuneResources(w, "Resources_02", SpellTooltip.Amounts(r.Owned));
            return w.Ui;
        }

        /// <summary>
        /// 005f7370 over a RuneMagic resources gathering: the k-th resource above 0 fills Resource_%02d (k from 1; missing
        /// ones are made from the Resource_01 template) by 005f7140 — ResourceIcon = the ResourcesInfo row's texture at
        /// +0x20 (00ad5aa0 → 006710a0: Icon16_15, after Icon +0x10 and SmallIcon +0x18), ResourceCount count = the amount
        /// with its width set to the text's (vf 0x58), both shown; the Resource_%02d windows after the last are hidden.
        /// </summary>
        static void FillRuneResources(StockWindow w, string gathering, int[] amounts)
        {
            if (w.Find(gathering) is not { } g || w.Find($"{gathering}/Resource_01") is not { } template) return;
            var tmpl = UiWindowCopy.Deep(template.Window);
            int k = 0;
            for (int i = 0; i < 7; i++)
            {
                if (amounts[i] <= 0) continue;
                k++;
                var slot = w.Find($"{gathering}/Resource_{k:00}") ?? w.Ui.Instantiate(tmpl, g.Window, default, $"Resource_{k:00}");
                slot.Window.Visible = slot.Visible = true;
                if (slot.FindChild("ResourceIcon", true, false) is UiNode icon) TownUi.SetPicture(icon, RuneResourceIcon(i));
                if (slot.FindChild("ResourceIconHolder", true, false) is UiNode holder) holder.Window.Visible = holder.Visible = true;
                if (slot.FindChild("ResourceCount", true, false) is UiNode count)
                {
                    count.Window.Visible = count.Visible = true;
                    count.SetValue("count", amounts[i].ToString());
                    int width = (int)Mathf.Ceil(count.MeasureText(0).X);
                    count.Window.Placement = count.Window.Placement.MergedWith(new H5.Core.Ui.UiPlacement { Size = (new H5.Core.Ui.Int2(width, count.Window.Placement.Size.Value.Y), true) });
                }
            }
            for (int j = k + 1; w.Find($"{gathering}/Resource_{j:00}") is { } extra; j++) extra.Window.Visible = extra.Visible = false;
            w.Ui.QueueRelayout();
        }

        static Texture2D? RuneResourceIcon(int index)
        {
            const string info = "GameMechanics/RefTables/ResourcesInfo.xdb";
            if (!Game.Instance.Fs.Exists(info)) return null;
            var item = Game.Instance.Xdb.Load(info).Root?.Element("objects")?.Elements("Item").ElementAtOrDefault(index);
            var href = (string?)item?.Element("obj")?.Element("Icon16_15")?.Attribute("href");
            return string.IsNullOrEmpty(href) ? null : UiResources.Instance.Texture(XdbRef.Parse(href, info).Path);
        }
    }
}
