namespace H5.Scripting.Lua;

/// <summary>
/// The script VM's number arithmetic as the game runs it: luaV_execute (0x004c9000..) keeps numbers as doubles but adds,
/// subtracts, multiplies and divides them with x87 FADD / FSUB / FMUL / FDIV (0x004c9314, 0x004c93af, 0x004c942d,
/// 0x004c94b4, 0x004c953d; the for loop's step 0x004c9918), under the game's control word _PC_24 | _RC_CHOP (see
/// H5.Core.Numerics.X87). Each result is the exact result chopped to a 24-bit mantissa (the exponent keeps the
/// register's range, so a double outside the float range stays finite), then stored as a double. Unary minus (FCHS),
/// comparisons and the parser's number literals (strtod, software) are exact.
/// Example (MMH55 H55-Library math.floor(34.1) = n − mod(n, 1) with mod's float argument): 34.0 in the game, not 34.0000015.
/// </summary>
public static class LuaArith
{
    const long Low = (1L << 29) - 1;   // the 29 mantissa bits below a 24-bit significand

    public static double Add(double a, double b)
    {
        double s = a + b;
        if (!double.IsFinite(s)) return s;
        double bb = s - a;
        double err = (a - (s - bb)) + (b - bb);   // TwoSum: exact = s + err
        return Chop(s, err);
    }

    public static double Sub(double a, double b) => Add(a, -b);

    public static double Mul(double a, double b)
    {
        double p = a * b;
        if (!double.IsFinite(p)) return p;
        return Chop(p, Math.FusedMultiplyAdd(a, b, -p));
    }

    public static double Div(double a, double b)
    {
        double q = a / b;
        if (!double.IsFinite(q) || q == 0) return q;
        double rem = Math.FusedMultiplyAdd(-q, b, a);   // exact: a − q·b; exact quotient = q + rem / b
        return Chop(q, rem == 0 ? 0 : (rem > 0) == (b > 0) ? 1 : -1);
    }

    /// <summary>Round toward zero to 24 significant bits; exact = p + err (err below half an ulp of p, sign is what counts).</summary>
    static double Chop(double p, double err)
    {
        if (p == 0) return p;
        long bits = BitConverter.DoubleToInt64Bits(p);
        long t = bits & ~Low;
        // p already on the 24-bit grid but the exact value lies below it in magnitude: one 24-bit step toward zero
        // (subtracting the unit also crosses a power of two correctly).
        if ((bits & Low) == 0 && err != 0 && (err > 0) != (p > 0)) t -= Low + 1;
        return BitConverter.Int64BitsToDouble(t);
    }
}
