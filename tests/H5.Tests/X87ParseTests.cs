using H5.Core.Numerics;

namespace H5.Tests;

/// <summary>
/// The engine's data-text conversions as traced from H5_Game.exe: 0x00a487b0 (float; exponent through 0x00497b50) and
/// 0x00a48100 (int). Cases follow the disassembly's branches; bit patterns pin the chopped arithmetic.
/// </summary>
public class X87ParseTests
{
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);

    [Theory]
    [InlineData("0", 0f)]
    [InlineData("12", 12f)]
    [InlineData("-7", -7f)]
    [InlineData("0.5", 0.5f)]
    [InlineData(".5", 0.5f)]          // no integer digits: the '.' branch still runs
    [InlineData("-.25", -0.25f)]
    [InlineData("1.5abc", 1.5f)]      // the first character outside the grammar ends the number
    [InlineData("12x", 12f)]
    [InlineData("1.5.3", 1.5f)]
    [InlineData("+1", 0f)]            // no '+' sign
    [InlineData(" 1", 0f)]            // no whitespace skipping
    [InlineData("abc", 0f)]
    [InlineData("", 0f)]
    [InlineData("1e", 1f)]            // 'e' with nothing after it: not an exponent
    [InlineData("1e-", 1f)]           // sign without digits: 10^0
    [InlineData("1E2", 100f)]
    [InlineData("1e+006", 1000000f)]  // MMH55 / stock data writes exponents like this
    [InlineData("3e2x", 300f)]
    public void ParseFloatGrammar(string text, float expected) => Assert.Equal(Bits(expected), Bits(X87.ParseFloat(text)));

    [Fact]
    public void MinusAloneIsNegativeZero() => Assert.Equal(Bits(-0f), Bits(X87.ParseFloat("-")));

    [Fact]
    public void NullIsZero() => Assert.Equal(0f, X87.ParseFloat((string?)null));

    [Fact]
    public void FractionDigitsAreChoppedStepByStep()
    {
        // p = p·0.1f, v = v + d·p, each chopped: "0.1" is 0.1f, but longer fractions fall below the nearest float.
        Assert.Equal(0x3dcccccdu, Bits(X87.ParseFloat("0.1")));
        float v = 0f, p = 1f;
        foreach (char c in "0627451") { p = X87.Mul(p, 0.1f); v = X87.AddExact(v, X87.Mul(c - '0', p)); }
        Assert.Equal(Bits(v), Bits(X87.ParseFloat("0.0627451")));
        Assert.NotEqual(Bits(0.0627451f), Bits(X87.ParseFloat("0.0627451")));
        // Integer digits: (v·10 + c) − 48 with the character code.
        Assert.Equal(Bits(16777216f), Bits(X87.ParseFloat("16777217")));   // chopped at 2^24
    }

    [Fact]
    public void NegativeExponentDividesThePower()
    {
        // 0x00497b50(10, -1) = 1 / 10 chopped: below 0.1f, so "1e-1" is not "0.1".
        Assert.Equal(Bits(X87.Div(1f, 10f)), Bits(X87.ParseFloat("1e-1")));
        Assert.NotEqual(Bits(X87.ParseFloat("0.1")), Bits(X87.ParseFloat("1e-1")));
        Assert.Equal(Bits(X87.Mul(X87.Div(1f, 1000f), 2f)), Bits(X87.ParseFloat("2e-3")));
        float m = X87.ParseFloat("3.03587");
        Assert.Equal(Bits(X87.Mul(X87.Div(1f, 1000000f), m)), Bits(X87.ParseFloat("3.03587e-006")));
        Assert.Equal(Bits(-X87.Mul(X87.Div(1f, 1000000f), m)), Bits(X87.ParseFloat("-3.03587e-006")));
    }

    [Fact]
    public void PowSquaresAndChops()
    {
        Assert.Equal(1f, X87.Pow(10f, 0));
        Assert.Equal(1e10f, X87.Pow(10f, 10));                  // exact: 5^10 < 2^24
        Assert.Equal(Bits(X87.Chop(1e11)), Bits(X87.Pow(10f, 11)));  // 10^3 · 10^8, chopped
        Assert.Equal(Bits(X87.Div(1f, 100f)), Bits(X87.Pow(10f, -2)));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("42", 42)]
    [InlineData("-12", -12)]
    [InlineData("1.5", 1)]
    [InlineData("+3", 0)]
    [InlineData(" 3", 0)]
    [InlineData("", 0)]
    [InlineData("0x1F", 31)]
    [InlineData("0xff", 255)]
    [InlineData("0x", 0)]
    [InlineData("0X10", 0)]          // only a lower-case 'x' starts hex
    [InlineData("-0x10", 0)]         // '-' then decimal digits: "0", then 'x' ends it
    [InlineData("0xFFFFFFFF", -1)]
    [InlineData("2147483648", int.MinValue)]   // wrapping arithmetic
    public void ParseIntGrammar(string text, int expected) => Assert.Equal(expected, X87.ParseInt(text));
}
