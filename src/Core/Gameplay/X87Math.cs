using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

/// <summary>
/// The original runs on the 32-bit .NET Framework, whose Math.Atan2 uses the x87 arctangent and
/// returns the correctly rounded result.
/// Modern .NET's Math.Atan2 is occasionally one unit in the last place away. This computes atan2 in 200-bit
/// fixed point and rounds once to double. It gave the original's result in all 3000 cases tried.
/// </summary>
public static class X87Math
{
    private const int Bits = 200;
    private static readonly BigInteger One = BigInteger.One << Bits;
    private static readonly BigInteger Pi = ComputePi();

    public static double Atan2(double y, double x)
    {
        if (double.IsNaN(y) || double.IsNaN(x) || double.IsInfinity(y) || double.IsInfinity(x)) return Math.Atan2(y, x);
        if (y == 0 || x == 0) return Math.Atan2(y, x); // exact cases (0, ±pi/2, ±pi, signed zeros) follow IEEE rules
        BigInteger ay = ToFixed(Math.Abs(y)), ax = ToFixed(Math.Abs(x));
        // angle in the first quadrant: atan(ay/ax), using atan(z) = pi/2 - atan(1/z) for z > 1
        BigInteger angle = ay <= ax ? Atan((ay << Bits) / ax) : (Pi >> 1) - Atan((ax << Bits) / ay);
        if (x < 0) angle = Pi - angle;
        double result = ToDouble(angle);
        return y < 0 ? -result : result;
    }

    // atan(z) for 0 <= z <= 1 in fixed point: two argument halvings z -> z / (1 + sqrt(1 + z^2)), then the series.
    private static BigInteger Atan(BigInteger z)
    {
        int halvings = 0;
        while (z > (One >> 3) && halvings < 4)
        {
            BigInteger root = Sqrt(One * One + z * z); // sqrt((1 + z^2) * 2^(2*Bits)) = sqrt(1 + z^2) * 2^Bits
            z = (z << Bits) / (One + root);
            halvings++;
        }
        BigInteger z2 = (z * z) >> Bits, term = z, sum = z;
        for (int n = 1; term != 0; n++)
        {
            term = -(term * z2 >> Bits);
            sum += term / (2 * n + 1);
        }
        return sum << halvings;
    }

    private static BigInteger ComputePi()
    {
        // Machin: pi = 16 atan(1/5) - 4 atan(1/239); series directly, independent of Atan's halving.
        static BigInteger Series(int inv)
        {
            BigInteger x = One / inv, x2 = One / (inv * inv), term = x, sum = x;
            for (int n = 1; term != 0; n++) { term = -(term * x2 >> Bits); sum += term / (2 * n + 1); }
            return sum;
        }
        return 16 * Series(5) - 4 * Series(239);
    }

    private static BigInteger Sqrt(BigInteger v)
    {
        if (v.IsZero) return v;
        BigInteger r = BigInteger.One << (int)((v.GetBitLength() + 1) / 2);
        while (true)
        {
            BigInteger next = (r + v / r) >> 1;
            if (next >= r) return r;
            r = next;
        }
    }

    private static BigInteger ToFixed(double v) // exact: v = mantissa * 2^exponent
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0) exponent++; else mantissa |= 1L << 52;
        int shift = exponent - 1075 + Bits;
        return shift >= 0 ? new BigInteger(mantissa) << shift : new BigInteger(mantissa) >> -shift;
    }

    private static double ToDouble(BigInteger v) // positive fixed-point value, rounded to nearest (ties to even)
    {
        long length = (long)v.GetBitLength();
        int drop = (int)Math.Max(0, length - 53);
        BigInteger top = v >> drop, rest = v - (top << drop);
        if (drop > 0)
        {
            BigInteger half = BigInteger.One << (drop - 1);
            if (rest > half || (rest == half && !top.IsEven)) top += 1;
        }
        return Math.ScaleB((double)top, drop - Bits);
    }
}
