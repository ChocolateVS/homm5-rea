namespace H5.Core.Numerics;

/// <summary>
/// The x87 control word the game runs under: 0x009dc690 calls _control87(0xa031f, 0xffffffff) — every exception
/// masked, _PC_24 (24-bit mantissa) and _RC_CHOP (round toward zero); 0x00d10bf0, 0x00838e10, 0x00c9fa80, 0x0041ecd0,
/// 0x007c98e0, 0x007ca990, 0x007e4420 and 0x007c9810 call it again. Every x87 result of the game (adventure, combat, AI, RMG) is
/// chopped to a float, and a plain FISTP (Ghidra prints ROUND) truncates like the C casts that set chop themselves.
/// Evidence beyond the call: the RMG road builder's sums (0x0091aee0) reproduce the nine stock RMG maps object for object
/// only this way.
/// </summary>
public static class X87
{
    /// <summary>Round toward zero to single precision.</summary>
    public static float Chop(double x)
    {
        float r = (float)x;
        if (Math.Abs((double)r) > Math.Abs(x)) r = x > 0 ? MathF.BitDecrement(r) : MathF.BitIncrement(r);
        return r;
    }

    /// <summary>FADD: the double sum of two floats is exact while their exponents lie within 29 bits of each other.</summary>
    public static float Add(float a, float b) => Chop((double)a + b);

    /// <summary>FMUL of two exact operands (a float, or an integer below 2^31 as FILD loads it), chopped from the exact product.</summary>
    public static float Mul(double a, double b)
    {
        double p = a * b;
        double err = Math.FusedMultiplyAdd(a, b, -p);   // exact product = p + err
        float r = (float)p;
        double d = (double)r - p;                       // exact (r and p are adjacent)
        if (p > 0 ? d > err : d < err) r = p > 0 ? MathF.BitDecrement(r) : MathF.BitIncrement(r);
        return r;
    }

    /// <summary>
    /// FADD of two exact operands of any size (a float, or a 64-bit integer as FILD qword loads it, below 2^53), chopped
    /// from the exact sum (the double sum is corrected with its rounding error).
    /// </summary>
    public static float AddExact(double a, double b)
    {
        double s = a + b;
        double bb = s - a, err = (a - (s - bb)) + (b - bb);   // TwoSum: exact sum = s + err
        if (s == 0) return Chop(err);
        float r = (float)s;
        double d = (double)r - s;                               // exact (r and s are adjacent)
        if (s > 0 ? d > err : d < err) r = s > 0 ? MathF.BitDecrement(r) : MathF.BitIncrement(r);
        return r;
    }

    /// <summary>FSUB of two floats (a − b), chopped like <see cref="Add"/>.</summary>
    public static float Sub(float a, float b) => Chop((double)a - b);

    /// <summary>FDIV of two exact operands (floats or FILD integers), chopped from the exact quotient.</summary>
    public static float Div(double a, double b)
    {
        float r = (float)(a / b);
        if (r == 0f) return r;
        // |r| > |a / b| exactly  ⇔  the residual r·b − a has the sign of a (either sign of b); FMA gives its sign exactly.
        double res = Math.FusedMultiplyAdd(r, b, -a);
        if (res != 0 && Math.Sign(res) == Math.Sign(a)) r = r > 0 ? MathF.BitDecrement(r) : MathF.BitIncrement(r);
        return r;
    }

    /// <summary>FSQRT of an exact non-negative operand, chopped.</summary>
    public static float Sqrt(double a)
    {
        float r = (float)Math.Sqrt(a);
        if (r > 0f && Math.FusedMultiplyAdd(r, r, -a) > 0) r = MathF.BitDecrement(r);
        return r;
    }

    /// <summary>
    /// FSIN / FCOS: not under the precision control (only FADD / FSUB / FMUL / FDIV / FSQRT are); the result keeps
    /// the 64-bit mantissa. Ours is the double result (<see cref="DetMath"/>, the same on every platform), which the next
    /// chopped operation or float store reads.
    /// </summary>
    public static double Sin(float a) => DetMath.Sin(a);

    /// <summary><see cref="Sin"/> for FCOS.</summary>
    public static double Cos(float a) => DetMath.Cos(a);
    /// <summary>
    /// The engine's text-to-float conversion for data files (0x00a487b0, used by the XML chunk reader's float field
    /// 0x009e2a50), every step under the game's control word: an optional '-'; integer digits v = (v·10 + c) − 48 (c the
    /// character code); after '.', per digit p = p · 0.1f then v = v + d·p (p from 1); the sign multiplies at the end.
    /// An exponent ('e' / 'E') multiplies by 0x00497b50(10, n), which is not traced: that case takes the correctly rounded
    /// value, chopped.
    /// </summary>
    public static float ParseFloat(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var s = text.Trim();
        int i = 0, sign = 1;
        if (i < s.Length && s[i] == '-') { sign = -1; i++; }
        float v = 0f;
        for (; i < s.Length && s[i] is >= '0' and <= '9'; i++)
            v = Sub(AddExact(Mul(v, 10.0), s[i]), 48f);
        if (i < s.Length && s[i] == '.')
        {
            float p = 1f;
            for (i++; i < s.Length && s[i] is >= '0' and <= '9'; i++)
            {
                p = Mul(p, 0.1f);
                v = AddExact(v, Mul(s[i] - '0', p));
            }
        }
        if (i < s.Length && s[i] is 'e' or 'E')
            return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? Chop(d) : v * sign;
        return v * sign;
    }
}
