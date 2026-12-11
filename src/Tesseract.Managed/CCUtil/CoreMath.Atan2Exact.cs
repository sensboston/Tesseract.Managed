// Exact fallback for the atan2 inputs that CORE-MATH cannot round.
//
// The accurate path of CORE-MATH atan2 (atan2.c, tint_tod) keeps about 129 bits beyond the
// rounding position. For an input whose true result lies closer than that to a rounding
// boundary the C code prints "Unexpected worst-case found" and calls exit(1). One such input
// is known: y,x = 0x1.8000000000003p-51, 0x1.0000000000003p+0 (about 152 identical bits after
// the round bit). A library function must not abort, so this file computes the correctly
// rounded result with integer arithmetic of 400 bits. It is not part of CORE-MATH.
//
// Method: with t = a/b in (0, 1] (exact integers), atan(t) = a*b/(a^2+b^2) * S with
// S = sum over n of c(n) * w^n, c(0) = 1, c(n+1) = c(n) * (2n+2)/(2n+3), w = a^2/(a^2+b^2) <= 1/2
// (Euler's series). pi is 4 * atan(1) by the same series. The quadrant is applied on exact
// rationals and the result is rounded to nearest, ties to even.
using System;
using System.Numerics;

namespace Tesseract.CCUtil;

internal static partial class CoreMath
{
    private const int ExactBits = 400;

    // Returns atan(a/b) as the rational num/den, with a, b > 0 integers and a <= b.
    private static void AtanRational(BigInteger a, BigInteger b, out BigInteger num, out BigInteger den)
    {
        BigInteger a2 = a * a;
        BigInteger sum = a2 + b * b;
        BigInteger w = (a2 << ExactBits) / sum;
        BigInteger term = BigInteger.One << ExactBits;
        BigInteger s = term;
        for (int n = 0; !term.IsZero; ++n)
        {
            term = ((term * w) >> ExactBits) * (2 * n + 2) / (2 * n + 3);
            s += term;
        }
        num = a * b * s;
        den = sum << ExactBits;
    }

    // Splits a finite positive double into m * 2^e with m an integer.
    private static void Decompose(double v, out BigInteger m, out int e)
    {
        long bits = BitConverter.DoubleToInt64Bits(v) & long.MaxValue;
        int be = (int)(bits >> 52);
        long frac = bits & 0xfffffffffffffL;
        if (be == 0)
        {
            m = frac;
            e = -1074;
        }
        else
        {
            m = frac | (1L << 52);
            e = be - 1075;
        }
    }

    // Rounds the positive rational num/den to the nearest double (ties to even).
    private static double RationalToDouble(BigInteger num, BigInteger den)
    {
        // The bit lengths give e0 with 2^(e0-1) < v < 2^(e0+1); then fix e0 so that
        // 2^e0 <= v < 2^(e0+1).
        long e0 = num.GetBitLength() - den.GetBitLength();
        BigInteger lo = e0 >= 0 ? den << (int)e0 : den;
        BigInteger n2 = e0 >= 0 ? num : num << (int)-e0;
        if (n2 < lo)
        {
            e0--;
        }
        long k = Math.Max(e0 - 52, -1074);
        // q = round(v / 2^k)
        BigInteger scaledNum = k >= 0 ? num : num << (int)-k;
        BigInteger scaledDen = k >= 0 ? den << (int)k : den;
        BigInteger q = BigInteger.DivRem(scaledNum, scaledDen, out BigInteger r);
        BigInteger twice = r << 1;
        int c = twice.CompareTo(scaledDen);
        if (c > 0 || (c == 0 && !q.IsEven))
        {
            q += BigInteger.One;
        }
        return Math.ScaleB((double)(ulong)q, (int)k);
    }

    // Correctly rounded atan2 for finite, nonzero y and x.
    internal static double Atan2Exact(double y, double x)
    {
        Decompose(Math.Abs(y), out BigInteger my, out int ey);
        Decompose(Math.Abs(x), out BigInteger mx, out int ex);
        bool inv = Math.Abs(y) > Math.Abs(x);
        // t = min/max as a/b with integers.
        BigInteger nmant = inv ? mx : my, dmant = inv ? my : mx;
        int ne = inv ? ex : ey, de = inv ? ey : ex;
        BigInteger a = ne >= de ? nmant << (ne - de) : nmant;
        BigInteger b = ne >= de ? dmant : dmant << (de - ne);
        BigInteger g = BigInteger.GreatestCommonDivisor(a, b);
        a /= g;
        b /= g;
        AtanRational(a, b, out BigInteger num, out BigInteger den);
        bool negative = y < 0;
        if (!inv && x > 0)
        {
            double r = RationalToDouble(num, den);
            return negative ? -r : r;
        }
        // pi/4 = atan(1); work in fixed point 2^-ExactBits from here: the result is at least pi/4.
        AtanRational(BigInteger.One, BigInteger.One, out BigInteger pn, out BigInteger pd);
        BigInteger one = BigInteger.One << ExactBits;
        BigInteger piOver4 = pn * one / pd;
        BigInteger t = num * one / den;
        BigInteger res;
        if (inv)
        {
            res = (piOver4 << 1) - t;
        }
        else
        {
            res = t;
        }
        if (x < 0)
        {
            res = (piOver4 << 2) - res;
        }
        double d = RationalToDouble(res, one);
        return negative ? -d : d;
    }
}
