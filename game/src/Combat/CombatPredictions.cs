using Godot;
using H5.Combat;
using H5.Core.Xdb;
using H5Reborn.Ui;

namespace H5Reborn.Combat;

/// <summary>
/// The two hover predictions of the original combat screen (exe 00a63020 builds them, 00545ae0
/// shows them):
/// the PredictionBox line at the bottom ("Attack. Damage: 30-45 (Kills: 2-3). Will retaliate",
/// Text/Game/CombatStrings/Predictions_Formats) and the small cursor_prediction label next to the
/// cursor ("Kills: 2-3" / "Retaliate: Yes", UI/CombatScreen-Heavy *-cursor-prediction.txt).
/// </summary>
public static class CombatPredictions
{
    public sealed record Prediction(string BoxMarkup, string? CursorMarkup);

    static Dictionary<string, string>? _ids;

    /// <summary>CombatStrings id (RPGRoot.xdb) → text, e.g. COMBAT_WILL_RETALIATE → "Will retaliate".</summary>
    public static string Str(string id)
    {
        if (_ids == null)
        {
            _ids = new(StringComparer.Ordinal);
            const string root = "GameMechanics/RPGStats/RPGRoot.xdb";
            foreach (var item in Game.Instance.Xdb.Load(root).Descendants("Item"))
            {
                var key = (string?)item.Element("ID");
                var href = (string?)item.Element("TextFileRef")?.Attribute("href");
                if (key != null && href != null && key.StartsWith("COMBAT_")) _ids[key] = XdbRef.Parse(href, root).Path;
            }
        }
        return _ids.TryGetValue(id, out var path) ? (UiResources.Instance.Text(path) ?? "").Trim() : "";
    }

    static string UiText(string path) => (UiResources.Instance.Text(path) ?? "").Trim();

    static string Fill(string template, params (string Name, string Value)[] values)
    {
        foreach (var (n, v) in values) template = template.Replace($"<value={n}>", v);
        return template;
    }

    static string Range(string simpleId, string separatedId, string minName, string maxName, int min, int max) =>
        min == max
            ? Fill(Str(simpleId), (minName, min.ToString()))
            : Fill(Str(separatedId), (minName, min.ToString()), (maxName, max.ToString()));

    /// <summary>Melee attack or shot (exe 00a63020).</summary>
    public static Prediction? Attack(Battle b, int attacker, int target, Cell? from, bool ranged)
    {
        if (b.PredictAttack(attacker, target, from, ranged) is not { } p) return null;
        string damage = Range("COMBAT_PREDICTION_DAMAGE_SIMPLE", "COMBAT_PREDICTION_DAMAGE_SEPARATED", "min_damage", "max_damage", p.MinDamage, p.MaxDamage);
        string kills = Range("COMBAT_PREDICTION_KILLS_SIMPLE", "COMBAT_PREDICTION_KILLS_SEPARATED", "min_kill", "max_kill", p.MinKills, p.MaxKills);
        string retaliate = Str(p.RetaliateKey);
        string box = p.Strikes < 2
            ? Fill(Str("COMBAT_PREDICTION_NORMAL_ATTACK"), ("damage", damage), ("kills", kills), ("retaliate", retaliate))
            : Fill(Str("COMBAT_PREDICTION_NORMAL_ATTACK_MULTIPLE"), ("damage", damage), ("kills", kills), ("retaliate", retaliate), ("attacks_count", p.Strikes.ToString()));
        string yesNo = Str(p.Retaliates ? "COMBAT_PREDICTION_YES" : "COMBAT_PREDICTION_NO");
        string cursor = KillsCursor(kills, damage)
                      + Fill(UiText("UI/CombatScreen-Heavy/retaliation-cursor-prediction.txt"), ("retaliate_cursor", yesNo));
        return new Prediction(box, cursor);
    }

    /// <summary>
    /// A spell aimed at a stack or a cell. Damage and kills come from resolving the cast on a copy
    /// of the battle (the original evaluates the same formulas without rolling); other spells show
    /// "Cast: Name" / "Cast: Name on unit X".
    /// </summary>
    public static Prediction? Spell(Battle b, CastSpellCmd cmd, string spellName, string? targetName)
    {
        if (cmd.TargetId is int stid && Special(b, cmd, stid, spellName, targetName) is { } special) return special;
        int damage = 0, killed = 0, healed = 0, resurrected = 0;
        bool anyDamage = false, anyHeal = false;
        try
        {
            var sim = new Battle(b.Db, b.State.Clone());
            var r = sim.Apply(cmd);
            if (r.Ok)
                foreach (var e in r.Events)
                {
                    if (e is Damaged d && (cmd.TargetId == null || d.Target == cmd.TargetId)) { damage += d.Damage; killed += d.Killed; anyDamage = true; }
                    else if (e is Healed h && (cmd.TargetId == null || h.Target == cmd.TargetId)) { healed += h.Amount; resurrected += h.Resurrected; anyHeal = true; }
                }
        }
        catch (Exception e) { GD.PushWarning($"[H5] spell prediction: {e.Message}"); }

        string box, cursor;
        if (anyDamage)
        {
            string dmg = Fill(Str("COMBAT_PREDICTION_DAMAGE_SIMPLE"), ("min_damage", damage.ToString()));
            string kills = Fill(Str("COMBAT_PREDICTION_KILLS_SIMPLE"), ("min_kill", killed.ToString()));
            box = Fill(Str("COMBAT_PREDICTION_DIRECT_DAMAGE_SPELL"), ("spell", spellName), ("damage", dmg), ("kills", kills));
            cursor = KillsCursor(kills, dmg);
            return new Prediction(box, cursor);
        }
        if (anyHeal && targetName != null)
        {
            box = Fill(Str("COMBAT_PREDICTION_FORMAT_RESURRECT"), ("target", targetName), ("hits_received", healed.ToString()), ("resurrected", resurrected.ToString()));
            cursor = Fill(UiText("UI/CombatScreen-Heavy/heal-cursor-prediction.txt"), ("hits_received", healed.ToString()))
                   + (resurrected > 0 ? Fill(UiText("UI/CombatScreen-Heavy/resurrect-cursor-prediction.txt"), ("resurrected", resurrected.ToString())) : "");
            return new Prediction(box, cursor);
        }
        box = targetName != null
            ? Fill(Str("COMBAT_CAST_SPELL_TARGETED"), ("spell", spellName), ("target", targetName))
            : Fill(Str("COMBAT_CAST_SPELL"), ("spell", spellName));
        return new Prediction(box, null);
    }

    /// <summary>
    /// The value map's kills line beside the cursor (00545ae0: "kills" present → kills_cursor_prediction_1). The cursor
    /// text takes every value of the box (00545ae0 walks the box's value list, 00b8f110 per entry), so MMH 5.5's line, which also
    /// shows &lt;value=damage&gt;, gets the box's damage.
    /// </summary>
    static string KillsCursor(string kills, string damage) => Fill(UiText("UI/CombatScreen-Heavy/kills-cursor-prediction-1.txt"), ("kills", kills), ("damage", damage));

    /// <summary>The CWorldValuedText float setter (vt 00e1d544 slot 0x24, 007c5f70): swprintf "%.2f".</summary>
    static string Float2(double v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Warcries (exe 009be2a0) and Plague (00982010 @ 00982759; Firewall, an area spell, goes to 00981650 instead) on a stack. The box keeps the values set before
    /// (COMBAT_CAST_SPELL_TARGETED's spell and target), so Call of Blood's &lt;value=target&gt; and the immunity text's
    /// &lt;value=target&gt; / &lt;value=spell&gt; are filled. Values set with the int setter (vf 0x28, "%d") are plain numbers;
    /// the duration uses the float setter ("%.2f"). Null when the spell has no such format.
    /// </summary>
    static Prediction? Special(Battle b, CastSpellCmd cmd, int target, string spellName, string? targetName)
    {
        var p = b.PredictWarcry(cmd.Side, cmd.Spell, target) ?? b.PredictDotSpell(cmd.Side, cmd.Spell, target);
        if (p == null) return null;
        string tn = targetName ?? "";
        switch (p.Kind)
        {
            case "IMMUNE":
                return new(Fill(Str("COMBAT_CANT_CAST_SPELL_IMMUNITY"), ("target", tn), ("spell", spellName)), null);
            case "CALL_OF_BLOOD":
                return new(Fill(Str("COMBAT_PREDICTION_CALL_OF_BLOOD"), ("spell", spellName), ("target", tn), ("rp", p.Value.ToString())), null);
            case "FEAR_MY_ROAR":
                return new(Fill(Str("COMBAT_PREDICTION_FEAR_MY_ROAR"), ("spell", spellName), ("target", tn), ("chance", p.Value.ToString())), null);
            case "DIRECT_DAMAGE":
                return new(Fill(Str("COMBAT_PREDICTION_DIRECT_DAMAGE_SPELL"), ("spell", spellName), ("damage", p.Damage.ToString()), ("kills", p.Kills.ToString())),
                    KillsCursor(p.Kills.ToString(), p.Damage.ToString()));
            case "DIRECT_DAMAGE_ABILITY":   // Word of the Chief: the hero-strike prediction 008cfbc0
                return new(Fill(Str("COMBAT_PREDICTION_DIRECT_DAMAGE_ABILITY"), ("spell", spellName), ("damage", p.Damage.ToString()), ("kills", p.Kills.ToString())),
                    KillsCursor(p.Kills.ToString(), p.Damage.ToString()));
            case "DOT":
                return new(Fill(Str("COMBAT_PREDICTION_DOT_SPELL"), ("spell", spellName), ("damage", p.Damage.ToString()), ("kills", p.Kills.ToString()),
                    ("duration", Float2(p.Turns))), KillsCursor(p.Kills.ToString(), p.Damage.ToString()));
        }
        return null;
    }

    /// <summary>
    /// A creature or hero ability: "Use: Name. Damage: x (Kills: y)." when it damages the target
    /// (COMBAT_PREDICTION_DIRECT_DAMAGE_ABILITY), else "Use: Name [on unit X]" (COMBAT_APPLY_ABILITY[_TARGETED]).
    /// Abilities with their own format (values from resolving the ability on a copy of the battle):
    /// Repair COMBAT_PREDICTION_FORMAT_REPAIR (exe FUN_00978880: hits_received, resurrected), Treant Union
    /// COMBAT_PREDICTION_TREANT_UNION (FUN_0097f610 case 0x143: target_hits / target_resurrected / caster_hits /
    /// caster_resurrected), Balor summoning COMBAT_PREDICTION_SUMMONBALOR (FUN_00860e20: amount_of_summoned), Consume
    /// Corpse COMBAT_PREDICTION_FORMAT_MANA_GAINED, with Exploding Corpses' damage _MANA_GAINED_DAMAGE (FUN_0097b690).
    /// </summary>
    public static Prediction Ability(Battle b, UseAbilityCmd cmd, string abilityName, string? targetName)
    {
        int damage = 0, killed = 0, allDamage = 0, allKilled = 0, summoned = 0, mana = 0;
        int tHits = 0, tRes = 0, cHits = 0, cRes = 0;
        bool any = false, anyAll = false, healedAny = false;
        try
        {
            var sim = new Battle(b.Db, b.State.Clone());
            int manaBefore = Actor.IsHero(cmd.ActorId) ? sim.State.Heroes[Actor.HeroSide(cmd.ActorId)].Mana : 0;
            var r = sim.Apply(cmd);
            if (r.Ok)
            {
                foreach (var e in r.Events)
                {
                    if (e is Damaged d)
                    {
                        allDamage += d.Damage; allKilled += d.Killed; anyAll = true;
                        if (cmd.TargetId is int tid && d.Target == tid) { damage += d.Damage; killed += d.Killed; any = true; }
                    }
                    else if (e is Healed h)
                    {
                        healedAny = true;
                        if (h.Target == cmd.TargetId) { tHits += h.Amount; tRes += h.Resurrected; }
                        else if (h.Target == cmd.ActorId) { cHits += h.Amount; cRes += h.Resurrected; }
                    }
                    else if (e is UnitSummoned us) summoned += us.Count;
                }
                if (Actor.IsHero(cmd.ActorId)) mana = sim.State.Heroes[Actor.HeroSide(cmd.ActorId)].Mana - manaBefore;
            }
        }
        catch (Exception e) { GD.PushWarning($"[H5] ability prediction: {e.Message}"); }
        string Dmg(int v) => Fill(Str("COMBAT_PREDICTION_DAMAGE_SIMPLE"), ("min_damage", v.ToString()));
        string Kills(int v) => Fill(Str("COMBAT_PREDICTION_KILLS_SIMPLE"), ("min_kill", v.ToString()));
        // The hit values are the heal pools the exe passes in (count × coefficient), not the hit points actually restored.
        int actorCount = b.State.Unit(cmd.ActorId)?.Count ?? 0, targetCount = cmd.TargetId is int ti ? b.State.Unit(ti)?.Count ?? 0 : 0;
        switch (cmd.Ability)
        {
            // Seduce (exe 0097f610 case 0x148): COMBAT_PREDICTION_SPELL_DURATION "Cast: <spell> for <duration> turn(s)".
            case "ABILITY_SEDUCE" when cmd.TargetId is int sdt && b.PredictSeduce(cmd.ActorId, sdt) is { } sd:
                return new(Fill(Str("COMBAT_PREDICTION_SPELL_DURATION"), ("spell", abilityName), ("target", targetName ?? ""), ("duration", Float2(sd.Turns))), null);
            // Wheel of Fortune (exe 0097f610 case 0x14c): the same box with the effect's turns.
            case "ABILITY_LUCK_GAMBLER" when b.PredictLuckGambler(cmd.ActorId) is { } lg:
                return new(Fill(Str("COMBAT_PREDICTION_SPELL_DURATION"), ("spell", abilityName), ("target", targetName ?? ""), ("duration", Float2(lg.Turns))), null);
            case "ABILITY_REPAIR" when healedAny:
                tHits = (int)(b.Db.Stats.Get("combat/Creatures/Academy/GremlinRepairPowerPreCreature", 5) * actorCount);
                return new(Fill(Str("COMBAT_PREDICTION_FORMAT_REPAIR"), ("hits_received", tHits.ToString()), ("resurrected", tRes.ToString())), null);
            case "ABILITY_TREEANT_UNION" when healedAny:
                tHits = actorCount * (int)b.Db.Stats.Get("combat/Creatures/Sylvan/TreeanUnionCasterHits", 4);
                cHits = targetCount * (int)b.Db.Stats.Get("combat/Creatures/Sylvan/TreeanUnionTargetHits", 20);
                return new(Fill(Str("COMBAT_PREDICTION_TREANT_UNION"), ("target_hits", tHits.ToString()), ("target_resurrected", tRes.ToString()),
                    ("caster_hits", cHits.ToString()), ("caster_resurrected", cRes.ToString())), null);
            case "ABILITY_BALOR_SUMMONIG" when summoned > 0:
                return new(Fill(Str("COMBAT_PREDICTION_SUMMONBALOR"), ("amount_of_summoned", summoned.ToString())), null);
            case "CONSUME_CORPSE" when mana > 0 || anyAll:
                return anyAll
                    ? new(Fill(Str("COMBAT_PREDICTION_FORMAT_MANA_GAINED_DAMAGE"), ("mana_amount", mana.ToString()), ("damage", Dmg(allDamage)), ("kills", Kills(allKilled))), null)
                    : new(Fill(Str("COMBAT_PREDICTION_FORMAT_MANA_GAINED"), ("mana_amount", mana.ToString())), null);
        }
        if (any)
            return new Prediction(Fill(Str("COMBAT_PREDICTION_DIRECT_DAMAGE_ABILITY"), ("spell", abilityName), ("damage", Dmg(damage)), ("kills", Kills(killed))),
                KillsCursor(Kills(killed), Dmg(damage)));
        return new(targetName != null
            ? Fill(Str("COMBAT_APPLY_ABILITY_TARGETED"), ("spell", abilityName), ("target", targetName))
            : Fill(Str("COMBAT_APPLY_ABILITY"), ("spell", abilityName)), null);
    }

    /// <summary>
    /// Hero strike (exe hover 008cfde0 → 008cfbc0, kind 0): a fresh valued text (00550e00) with the
    /// COMBAT_PREDICTION_NORMAL_ATTACK template and only two integer values, "damage" = the strike's vf 8(0, target)
    /// (00bc1b90 kind 0, the plain strike: `Battle.PredictHeroAttack`) and "kills" = 00a6bd90(target, damage, 1).
    /// No "retaliate" value is set, so that tag stays empty, and the cursor (00545ae0) gets only the kills line.
    /// </summary>
    public static Prediction? HeroAttack(Battle b, int side, int target)
    {
        if (b.PredictHeroAttack(side, target) is not { } p) return null;
        string k = p.Kills.ToString();
        string box = Fill(Str("COMBAT_PREDICTION_NORMAL_ATTACK"), ("damage", p.Damage.ToString()), ("kills", k), ("retaliate", ""));
        string cursor = KillsCursor(k, p.Damage.ToString());
        return new Prediction(box, cursor);
    }
}
