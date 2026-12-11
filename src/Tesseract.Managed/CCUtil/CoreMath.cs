// Port of CORE-MATH src/binary64/sin/sin.c and src/binary64/cos/cos.c
// (correctly rounded sin and cos for binary64), repository
// https://gitlab.inria.fr/core-math/core-math, commit e2e6db2d8dcbef1d586b0c7f10935822d0958d3e.
// Copyright (c) 2026 Paul Zimmermann and Alexei Sibidanov (sin.c),
// Copyright (c) 2026 Paul Zimmermann (cos.c). MIT license, see licenses/CORE-MATH-MIT.txt.
//
// Only exact operations are used: double arithmetic, Math.FusedMultiplyAdd where the C code
// calls __builtin_fma, bit conversions, Math.Abs, Math.CopySign, Math.Round (nearest even) and
// UInt128 integer arithmetic. No Math.Sin, Math.Cos, Math.Atan2, Math.Exp or Math.Log.
// The results are the correctly rounded values, so they do not depend on the platform.
// The floating-point status flags and errno of the C code are not modeled.
using System;
using System.Numerics;

namespace Tesseract.CCUtil;

/// <summary>Correctly rounded double-precision sin, cos and atan2 (ports of CORE-MATH).</summary>
internal static partial class CoreMath
{
    // sin.c: pih = -0x1.921fb54442d18p-13, pil = -0x1.1a62633145c07p-67.
    private const double Pih = -0.00019174759848570515;
    private const double Pil = -7.474650873702107e-21;

    // sin.c: invpi = 0x1.45f306dc9c883p+12.
    private const double InvPi = 5215.189175235227;

    // sin.c: Sgn[] = { 0x1p-53, -0x1p-53 } in u128_tod.
    private const double Pow2M53 = 1.1102230246251565e-16;

    // sin.c: fasttwosum.
    private static double FastTwoSum(double x, double y, out double e)
    {
        double s = x + y;
        double z = s - x;
        e = y - z;
        return s;
    }

    // sin.c: fastsum.
    private static double FastSum(double xh, double xl, double yh, double yl, out double e)
    {
        double sh = FastTwoSum(xh, yh, out double sl);
        e = (xl + yl) + sl;
        return sh;
    }

    // sin.c: muldd.
    private static double MulDD(double xh, double xl, double ch, double cl, out double l)
    {
        double ahhh = xh * ch;
        l = (xh * cl + xl * ch) + Math.FusedMultiplyAdd(xh, ch, -ahhh);
        return ahhh;
    }

    private static UInt128 Mul64(ulong a, ulong b)
    {
        ulong hi = Math.BigMul(a, b, out ulong lo);
        return new UInt128(hi, lo);
    }

    // sin.c: mhUU, high 128 bits of the 256-bit product with the low-low product dropped.
    private static UInt128 MhUU(UInt128 a, UInt128 b)
    {
        ulong ah = (ulong)(a >> 64), al = (ulong)a;
        ulong bh = (ulong)(b >> 64), bl = (ulong)b;
        UInt128 ahbh = Mul64(ah, bh);
        UInt128 ahbl = Mul64(ah, bl);
        UInt128 albh = Mul64(al, bh);
        return ahbh + ((ahbl >> 64) + (albh >> 64));
    }

    // sin.c: u128_tod, round (-1)^s*r/2^128 to double.
    private static double U128ToDouble(UInt128 r, int s)
    {
        int sh = BitOperations.LeadingZeroCount((ulong)(r >> 64));
        ulong h = (ulong)(r >> (75 - sh));
        int rbit = (int)((ulong)(r >> (74 - sh)) & 1UL);
        double sgn = s == 0 ? Pow2M53 : -Pow2M53;
        ulong vbits = (ulong)BitConverter.DoubleToInt64Bits(sgn);
        vbits -= (ulong)sh << 52;
        double v = BitConverter.Int64BitsToDouble((long)vbits);
        double low = rbit == 0 ? 0.375 : 0.75;
        double a = h * v, b = low * v;
        return a + b;
    }

    // sin.c: evalPS.
    private static UInt128 EvalPS(UInt128 u, UInt128 u2, UInt128 u2h, UInt128 u4)
    {
        UInt128 sh = PS[2] - PS[3] * u2h;
        sh = MhUU(sh, u4);
        UInt128 s = MhUU(PS[1], u2);
        s = PS[0] - s;
        s = s + sh;
        return MhUU(s, u);
    }

    // sin.c: evalPC.
    private static UInt128 EvalPC(UInt128 u2, UInt128 u2h, UInt128 u4)
    {
        UInt128 sh = PC[3] - u2h * PC[4];
        sh = PC[2] - MhUU(sh, u2);
        UInt128 s = MhUU(PC[1], u2);
        s = PC[0] - s;
        return s + MhUU(sh, u4);
    }

    // sin.c: reduce_large, argument reduction for x >= 2^31 (x positive).
    private static ulong ReduceLarge(out double r, double x)
    {
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(x);
        int e = (int)((bits >> 52) & 0x7ff);
        ulong m = (1UL << 52) | (bits & 0xfffffffffffffUL);
        int i = (e - 1011) / 64;
        int f = (e - 1011) & 0x3f;
        ulong v0, v1;
        if (f == 0)
        {
            v0 = T2Pi[i];
            v1 = T2Pi[i + 1];
        }
        else
        {
            v0 = (T2Pi[i] << f) | (T2Pi[i + 1] >> (64 - f));
            v1 = (T2Pi[i + 1] << f) | (T2Pi[i + 2] >> (64 - f));
        }
        UInt128 u = new UInt128(v0, v1);
        u = (UInt128)m * u;
        UInt128 magic = (UInt128.One << 112) + ((UInt128)129 << 52);
        u += magic;
        double t = (double)(ulong)((u << 15) >> 75);
        r = t * 3.3881317890172014e-21 - 1.52587890625e-05; // 0x1p-68, 0x1p-16
        return (ulong)(u >> 113);
    }

    // sin.c: reduce_large_acc, argument reduction for the accurate path.
    private static ulong ReduceLargeAcc(out UInt128 r, out int neg, double x)
    {
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(x);
        int e = (int)((bits >> 52) & 0x7ff);
        ulong m = (1UL << 52) | (bits & 0xfffffffffffffUL);
        int i = -1 + (e - 947) / 64;
        int f = (e - 1011) & 0x3f;
        ulong v0 = i >= 0 ? T2Pi[i] : 0UL, v1 = T2Pi[i + 1], v2 = T2Pi[i + 2];
        if (f != 0)
        {
            v0 = (v0 << f) | (v1 >> (64 - f));
            v1 = (v1 << f) | (v2 >> (64 - f));
            v2 = (v2 << f) | (T2Pi[i + 3] >> (64 - f));
        }
        UInt128 u = new UInt128(v0, v1);
        u = (UInt128)m * u;
        UInt128 v = (UInt128)m * (UInt128)v2;
        u += v >> 64;
        ulong k = (ulong)(u >> (128 - 13));
        UInt128 mask = new UInt128(0x7ffffffffffffUL, 0xffffffffffffffffUL);
        u &= mask;
        neg = (int)(u >> 114);
        if (neg != 0)
        {
            k = (k + 1) & ((1UL << 13) - 1);
            u = mask + UInt128.One - u;
        }
        r = u;
        return k;
    }

    // sin.c: sin_large_accurate, accurate path for |x| >= 2^-16.
    private static double SinLargeAccurate(double x)
    {
        ulong k = ReduceLargeAcc(out UInt128 r, out int neg, x);

        r <<= 3;
        UInt128 u2 = MhUU(r, r), u4 = MhUU(u2, u2), u2h = u2 >> 64;

        int sbit = x > 0 ? 0 : 1;
        sbit ^= (int)(k >> 12);
        int i1 = (int)((k >> 6) & 0x3f), i2 = (int)(k & 0x3f);

        UInt128 s1u, c1u, t;
        UInt128 s1 = i1 <= 32 ? S1u[i1] : S1u[64 - i1];
        UInt128 c1 = i1 <= 32 ? S1u[32 - i1] : S1u[i1 - 32];
        s1u = MhUU(s1, C2u[i2]);
        t = MhUU(c1, S2u[i2]);
        s1u = i1 < 32 ? s1u + t : s1u - t;

        c1u = MhUU(c1, C2u[i2]);
        t = MhUU(s1, S2u[i2]);
        c1u = i1 < 32 ? c1u - t : c1u + t;

        UInt128 sr = EvalPS(r, u2, u2h, u4);
        UInt128 cr = EvalPC(u2, u2h, u4);

        s1u = MhUU(s1u, cr);
        c1u = MhUU(c1u, sr);

        if ((i1 < 32) ^ (neg != 0))
        {
            s1u += c1u;
        }
        else if (s1u < c1u)
        {
            s1u = c1u - s1u;
            sbit ^= 1;
        }
        else
        {
            s1u -= c1u;
        }
        return U128ToDouble(s1u, sbit);
    }

    // sin.c: sin_small_accurate, accurate path for |x| < 2^-16.
    private static double SinSmallAccurate(double x)
    {
        // c = {-0x1.5555555555555p-3, -0x1.55554b00de7e8p-57, 0x1.111111110848p-7}
        const double c0 = -0.16666666666666666;
        const double c1 = -9.251854266180608e-18;
        const double c2 = 0.00833333333327091;
        double x2h = x * x, x2l = Math.FusedMultiplyAdd(x, x, -x2h);
        double h = c2 * x2h;
        h += c1;
        h = FastTwoSum(c0, h, out double l);
        h = MulDD(h, l, x2h, x2l, out l);
        h = MulDD(h, l, x, 0.0, out l);
        h = FastTwoSum(x, h, out double t);
        l += t;
        return h + l;
    }

    // sin.c: cr_sin_moderate, fast path for 2^-26 < |x| < 2^31.
    private static double SinModerate(double x, int sbit)
    {
        double ax = Math.Abs(x);
        double k = Math.Round(InvPi * ax);
        double rh = Math.FusedMultiplyAdd(k, Pih, ax), rl = k * Pil;

        double r = rh + rl;
        double r2 = r * r;
        long j = (long)k;
        sbit ^= (int)((j >> 14) & 1);
        int i1 = (int)((j >> 7) & 0x7f), i2 = (int)(j & 0x7f);
        double s1h, s1l, s2h, s2l;
        s1h = MulDD(U1[4 * i1], U1[4 * i1 + 1], U2[4 * i2 + 2], U2[4 * i2 + 3], out s1l);
        s2h = MulDD(U2[4 * i2], U2[4 * i2 + 1], U1[4 * i1 + 2], U1[4 * i1 + 3], out s2l);
        double sh0 = FastSum(s1h, s1l, s2h, s2l, out double sl0);
        double ch0 = U1[4 * i1 + 2] * U2[4 * i2 + 2] - U1[4 * i1] * U2[4 * i2];

        // 0x1.55555553068fp-3, 0x1.55555553bfd3p-5
        double sh = r * (1.0 - 0.16666666659950335 * r2);
        double ch = r2 * (-0.5 + 0.041666666655141404 * r2);
        double fh = sh0, fl = sl0 + sh0 * ch + ch0 * sh;
        double sg = sbit == 0 ? 1.0 : -1.0;
        fh = sg * fh;
        fl = sg * fl;
        const double eps = 1.0122043719688889e-19; // 0x1.dep-64
        double lb = fh + (fl - eps), ub = fh + (fl + eps);
        if (ub == lb)
        {
            return lb;
        }
        if (Math.Abs(x) < 1.52587890625e-05) // 0x1p-16
        {
            return SinSmallAccurate(x);
        }
        return SinLargeAccurate(x);
    }

    // sin.c: cr_sin_large, fast path for |x| >= 2^31.
    private static double SinLarge(double x)
    {
        double ax = Math.Abs(x);
        ulong j = ReduceLarge(out double r, ax);
        int sbit = x > 0 ? 0 : 1;

        double r2 = r * r;
        sbit ^= (int)(j >> 14);
        int i1 = (int)((j >> 7) & 0x7f), i2 = (int)(j & 0x7f);
        double s1h, s1l, s2h, s2l;
        s1h = MulDD(U1[4 * i1], U1[4 * i1 + 1], U2[4 * i2 + 2], U2[4 * i2 + 3], out s1l);
        s2h = MulDD(U2[4 * i2], U2[4 * i2 + 1], U1[4 * i1 + 2], U1[4 * i1 + 3], out s2l);
        double sh0 = FastSum(s1h, s1l, s2h, s2l, out double sl0);
        double ch0 = U1[4 * i1 + 2] * U2[4 * i2 + 2] - U1[4 * i1] * U2[4 * i2];

        // 0x1.921fb54442d18p2, 0x1.4abbcdb6b26d1p5, -0x1.3bd3cc9be45dep4, 0x1.03c1eee483083p6
        double sh = r * (6.283185307179586 - 41.341700961418276 * r2);
        double ch = r2 * (-19.739208802178716 + 64.93938786554104 * r2);
        double fh = sh0, fl = sl0 + sh0 * ch + ch0 * sh;
        double sg = sbit == 0 ? 1.0 : -1.0;
        fh = sg * fh;
        fl = sg * fl;
        const double eps = 1.088437337221776e-19; // 0x1.01p-63
        double lb = fh + (fl - eps), ub = fh + (fl + eps);
        if (lb == ub)
        {
            return lb;
        }
        return SinLargeAccurate(x);
    }

    /// <summary>Correctly rounded sine (CORE-MATH cr_sin).</summary>
    internal static double Sin(double x)
    {
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(x);
        int e = (int)((bits >> 52) & 0x7ff);
        if (e < 0x3ff - 26)
        {
            // |x| < 2^-26: sin(x) is x rounded; the fma gives the right sign and rounding.
            ulong au = bits << 1;
            if (au == 0)
            {
                return x;
            }
            return Math.FusedMultiplyAdd(x, -5.551115123125783e-17, x); // -0x1p-54
        }
        if (e < 0x3ff + 31)
        {
            return SinModerate(x, (int)(bits >> 63));
        }
        if (e == 0x7ff)
        {
            return BitConverter.Int64BitsToDouble(0x7ff8000000000000L);
        }
        return SinLarge(x);
    }
}
