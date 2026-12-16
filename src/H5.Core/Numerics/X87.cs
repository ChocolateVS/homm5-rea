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
        if (r == 0f || !float.IsFinite(r)) return r;   // 0 / 0 → NaN, x / 0 → ±inf (masked exceptions), as FDIV gives them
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
    /// The engine's text-to-float conversion for data files (0x00a487b0; the XML chunk reader's float field 0x009e2a50 gives it
    /// an element's or attribute's text and length, the console and attribute-variant readers reach it through 0x00a48b40).
    /// Every step runs under the game's control word (24-bit, chop). It reads, in order:
    /// an optional '-' (no '+', no whitespace skipping); integer digits v = (v·10 + c) − 48 (c the character code, FIADD);
    /// after '.', per digit p = p·0.1f then v = v + d·p (p from 1; the 4-digit unrolled loop does the same operations);
    /// then 'e' / 'E' with at least one character after it: an optional '-' / '+', exponent digits n = trunc((n·10 + c) − 48)
    /// (float arithmetic, FISTP under chop), and v = 0x00497b50(10, ±n) · v (<see cref="Pow"/>). The sign multiplies at the
    /// end (FIMUL ±1). The first character that fits none of these ends the number: garbage after a number is ignored, a
    /// text that starts with anything else is 0 (" 1" and "+1" are 0; "-" is −0). An empty text is 0.
    /// Not modelled: the register's extended exponent range (an exponent result beyond float range stays finite until
    /// the caller's store); no game data comes near it.
    /// </summary>
    public static float ParseFloat(string? text) => text == null ? 0f : ParseFloat(text.AsSpan());

    /// <inheritdoc cref="ParseFloat(string?)"/>
    public static float ParseFloat(ReadOnlySpan<char> s)
    {
        int i = 0, n = s.Length, sign = 1;
        if (n > 0 && s[0] == '-') { sign = -1; i = 1; }
        float v = 0f;
        for (; i < n && s[i] is >= '0' and <= '9'; i++)
            v = Sub(AddExact(Mul(v, 10.0), s[i]), 48f);
        if (i == n) return v * sign;
        if (s[i] == '.')
        {
            float p = 1f;
            for (i++; i < n && s[i] is >= '0' and <= '9'; i++)
            {
                p = Mul(p, 0.1f);
                v = AddExact(v, Mul(s[i] - '0', p));
            }
        }
        if (i < n && s[i] is 'e' or 'E' && i + 1 < n)
        {
            int j = i + 1, esign = 1;
            if (s[j] == '-') { esign = -1; j++; }
            else if (s[j] == '+') j++;
            int e = 0;
            for (; j < n && s[j] is >= '0' and <= '9'; j++)
                e = Fist(Sub(AddExact(Mul(e, 10.0), s[j]), 48f));
            v = Mul(Pow(10f, unchecked(e * esign)), v);
        }
        return v * sign;
    }

    /// <summary>FISTP under round-toward-zero: truncation; NaN or out of int range gives the integer indefinite 0x80000000.</summary>
    public static int Fist(double x) => double.IsNaN(x) || x >= 2147483648.0 || x <= -2147483649.0 ? int.MinValue : (int)x;

    /// <summary>
    /// 0x00497b50: x^n by squaring (r = 1; per bit of |n|: r = r·b when set, b = b·b while bits remain), each product
    /// chopped; a negative n gives 1 / r.
    /// </summary>
    public static float Pow(float x, int n)
    {
        uint u = n < 0 ? unchecked((uint)-n) : (uint)n;
        float r = 1f, b = x;
        while (true)
        {
            if ((u & 1) != 0) r = Mul(r, b);
            u >>= 1;
            if (u == 0) break;
            b = Mul(b, b);
        }
        return n < 0 ? Div(1f, r) : r;
    }

    /// <summary>
    /// The engine's text-to-int conversion for data files (0x00a48100; the XML chunk reader's int field 0x009e27d0): "0x"
    /// followed by hex digits (either case; no sign) when the text is at least two characters long, else an optional '-'
    /// and decimal digits v = (c − 48) + v·10 in wrapping 32-bit arithmetic. The first other character ends the number;
    /// no whitespace or '+' is accepted ("1.5" is 1, " 1" is 0).
    /// </summary>
    public static int ParseInt(ReadOnlySpan<char> s)
    {
        int n = s.Length, v = 0;
        unchecked
        {
            if (n >= 2 && s[0] == '0' && s[1] == 'x')
            {
                for (int i = 2; i < n; i++)
                {
                    int d = s[i] switch { >= '0' and <= '9' => s[i] - '0', >= 'a' and <= 'f' => s[i] - 'a' + 10, >= 'A' and <= 'F' => s[i] - 'A' + 10, _ => -1 };
                    if (d < 0) break;
                    v = v * 16 + d;
                }
                return v;
            }
            int k = 0, sign = 1;
            if (n > 0 && s[0] == '-') { sign = -1; k = 1; }
            for (; k < n && s[k] is >= '0' and <= '9'; k++) v = s[k] - '0' + v * 10;
            return sign * v;
        }
    }
}
