using System.Xml.Linq;
using H5.Core.Numerics;

namespace H5.Core.Data;

/// <summary>Small typed accessors for .xdb elements. Missing values fall back to defaults.</summary>
public static class XmlHelpers
{
    public static string Str(this XElement? e, string name, string def = "") =>
        e?.Element(name)?.Value.Trim() ?? def;

    /// <summary>
    /// An int field of game data as the exe's XML reader takes it (0x009e27d0 → 0x00a48100, <see cref="X87.ParseInt"/>): "0x" hex
    /// or an optional '-' and decimal digits in wrapping arithmetic, ending at the first other character (no whitespace skipping,
    /// "1.5" is 1, "true" is 0); <paramref name="def"/> only when the element is absent or a container. Every int of game data
    /// goes through here, <see cref="IntValue"/> or <see cref="ParseInt(string?, int)"/>: XmlIntScanTests.
    /// </summary>
    public static int Int(this XElement? e, string name, int def = 0) => IntValue(e?.Element(name), def);

    /// <inheritdoc cref="Int"/>
    public static int IntValue(XElement? e, int def = 0) => e == null || e.HasElements ? def : X87.ParseInt(e.Value);

    /// <summary>An int text of game data (an Item, a parameter) through <see cref="X87.ParseInt"/>; <paramref name="def"/> when null.</summary>
    public static int ParseInt(string? s, int def = 0) => s == null ? def : X87.ParseInt(s);

    /// <summary>A float field read as the exe reads it (<see cref="X87.ParseFloat(string?)"/>), widened to double.</summary>
    public static double Dbl(this XElement? e, string name, double def = 0) => e?.Element(name) is { HasElements: false } x ? X87.ParseFloat(x.Value) : def;

    /// <summary>
    /// A float field of game data as the exe's XML reader takes it (0x009e2a50 → 0x00a487b0, <see cref="X87.ParseFloat(string?)"/>):
    /// the element's text through the engine's chopped conversion; <paramref name="def"/> only when the element is absent
    /// (or is a container, which the reader does not take as a number). An empty element is 0 like in the exe.
    /// Every float of game data (xdb / xml) goes through here or <see cref="ParseFloat(string?, float)"/>: XmlFloatScanTests.
    /// </summary>
    public static float Flt(this XElement? e, string name, float def = 0) => FloatValue(e?.Element(name), def);

    /// <inheritdoc cref="Flt"/>
    public static float FloatValue(XElement? e, float def = 0) => e == null || e.HasElements ? def : X87.ParseFloat(e.Value);

    /// <summary>A float text of game data (an Item, an attribute) through <see cref="X87.ParseFloat(string?)"/>; <paramref name="def"/> when null.</summary>
    public static float ParseFloat(string? s, float def = 0) => s == null ? def : X87.ParseFloat(s);

    public static bool Bool(this XElement? e, string name, bool def = false) => BoolValue(e?.Element(name), def);

    /// <summary>
    /// A bool field: "true"/"1" is true, anything else false (MMH55 ships a "fale" in a main menu layout; a strict
    /// parse would throw), <paramref name="def"/> when the element is absent.
    /// </summary>
    public static bool BoolValue(XElement? e, bool def = false)
    {
        var s = e?.Value.Trim();
        return s == null ? def : s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
    }

    public static string? Href(this XElement? e, string name)
    {
        var h = (string?)e?.Element(name)?.Attribute("href");
        return string.IsNullOrEmpty(h) ? null : h;
    }

    public static IEnumerable<XElement> Items(this XElement? e, string name) =>
        e?.Element(name)?.Elements("Item") ?? Enumerable.Empty<XElement>();

    public static List<string> StrItems(this XElement? e, string name) =>
        e.Items(name).Select(i => i.Value.Trim()).Where(s => s.Length > 0).ToList();

    /// <summary><see cref="ParseFloat(string?, float)"/> widened to double (<paramref name="def"/> when null).</summary>
    public static double ParseDouble(string? s, double def = 0) => s == null ? def : X87.ParseFloat(s);
}

public enum Mastery { None = 0, Basic = 1, Advanced = 2, Expert = 3, Ultimate = 4 }

public static class MasteryParse
{
    public static Mastery Parse(string s) => s switch
    {
        "MASTERY_BASIC" => Mastery.Basic,
        "MASTERY_ADVANCED" => Mastery.Advanced,
        "MASTERY_EXPERT" => Mastery.Expert,
        "MASTERY_EXTRA_EXPERT" => Mastery.Ultimate,
        _ => Mastery.None,
    };
}

public sealed record Resources(int Wood, int Ore, int Mercury, int Crystal, int Sulfur, int Gem, int Gold)
{
    public static Resources Parse(XElement? e) => new(
        e.Int("Wood"), e.Int("Ore"), e.Int("Mercury"), e.Int("Crystal"), e.Int("Sulfur"), e.Int("Gem"), e.Int("Gold"));
}

/// <summary>A "Base + PerPower * SpellPower" pair as used throughout spell and RPG data.</summary>
public readonly record struct PowerFormula(double Base, double PerPower)
{
    public double Eval(double power) => Base + PerPower * power;

    /// <summary>
    /// The exe's evaluation (H5_Game.exe 00a34c40): FILD power · PerPower + Base, both stored as floats, each step chopped
    /// under the game's x87 control word (24-bit precision, round toward zero).
    /// </summary>
    public float EvalX87(double power) => H5.Core.Numerics.X87.Add(H5.Core.Numerics.X87.Mul(power, (float)PerPower), (float)Base);
    public static PowerFormula Parse(XElement e) => new(e.Dbl("Base"), e.Dbl("PerPower"));
}
