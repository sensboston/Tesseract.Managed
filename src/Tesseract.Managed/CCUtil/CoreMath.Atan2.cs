// Port of CORE-MATH src/binary64/atan2/atan2.c (correctly rounded atan2 for binary64),
// repository https://gitlab.inria.fr/core-math/core-math, commit
// e2e6db2d8dcbef1d586b0c7f10935822d0958d3e.
// Copyright (c) 2024-2025 Paul Zimmermann and Alexei Sibidanov.
// MIT license, see licenses/CORE-MATH-MIT.txt.
// The 192-bit arithmetic is in CoreMath.Tint.cs, the tables in CoreMath.Tables.cs.
//
// The floating-point status flags and errno of the C code are not modeled.
using System;

namespace Tesseract.CCUtil;

internal static partial class CoreMath
{
    // atan2.c: PI_H + PI_L, PI_OVER2_H + PI_OVER2_L. Each pair rounds to its high part.
    private const double PiH = 3.141592653589793;            // 0x1.921fb54442d18p+1
    private const double PiL = 1.2246467991473532e-16;       // 0x1.1a62633145c07p-53
    private const double PiOver2H = 1.5707963267948966;      // 0x1.921fb54442d18p+0
    private const double PiOver2L = 6.123233995736766e-17;   // 0x1.1a62633145c07p-54

    // atan2.c: O[8][2], flattened as [2*kw + k].
    private static readonly double[] Atan2O =
    {
        0.0, 0.0,
        PiOver2H, PiOver2L,
        0.0, 0.0,
        -PiOver2H, -PiOver2L,
        PiH, PiL,
        PiOver2H, PiOver2L,
        -PiH, -PiL,
        -PiOver2H, -PiOver2L,
    };

    // atan2.c: atan2_accurate, a type [29,29] rational approximation of atan(z) for 0 <= z <= 1.
    private static double Atan2Accurate(double y, double x)
    {
        double t = y / x;

        if (t == 0)
        {
            if (x > 0)
            {
                return t;
            }
            return y > 0 ? PiH + PiL : -PiH - PiL;
        }
        double corr = Math.FusedMultiplyAdd(t, x, -y);
        if (corr == 0 && x > 0)
        {
            if (Math.Abs(t) <= 1.3538603431225864e-08) // 0x1.d12ed0af1a27fp-27
            {
                if (Math.Abs(y) >= 3.610388751729659e-276) // 0x1p-915
                {
                    return Math.FusedMultiplyAdd(t, -5.551115123125783e-17, t); // -0x1p-54
                }
                // 0x1p105
                corr = Math.FusedMultiplyAdd(t * 4.056481920730334e+31, x, -y * 4.056481920730334e+31);
                if (corr == 0)
                {
                    return Math.FusedMultiplyAdd(t, -5.551115123125783e-17, t);
                }
            }
        }

        bool inv = Math.Abs(y) > Math.Abs(x);
        Tint z = default, p = default, q = default;
        if (inv)
        {
            DivTintD(ref z, x, y);
        }
        else
        {
            DivTintD(ref z, y, x);
        }

        if (!inv && x > 0 && z.Ex <= -96)
        {
            ulong zh = z.H, zm = z.M, zl = z.L;
            zl -= 2;
            zm -= zl < 2 ? 1UL : 0UL;
            zh -= zm < 1 ? 1UL : 0UL;
            z.Hm = new UInt128(zh, zm);
            z.L = zl;
            return TintToD(z, 1, y, x);
        }

        ulong sz = z.Sgn;
        z.Sgn = 0;
        p = Atan2P[29];
        q = Atan2Q[29];
        for (int i = 28; i >= 0; i--)
        {
            MulTint(ref p, p, z);
            MulTint(ref q, q, z);
            AddTint(ref p, p, Atan2P[i]);
            AddTint(ref q, q, Atan2Q[i]);
        }
        MulTint(ref p, p, z);
        DivTint(ref z, p, q);

        ulong err = 662;
        z.Sgn = sz;
        if (inv)
        {
            if (z.Sgn == 0)
            {
                z.Sgn = 1;
                AddTint(ref z, TintPi2, z);
            }
            else
            {
                AddTint(ref z, TintPi2, z);
                z.Sgn = 1;
            }
            err = 524;
        }
        if (x < 0)
        {
            if (z.Sgn == 0)
            {
                z.Sgn = 1;
                AddTint(ref z, TintPi, z);
                z.Sgn = 1;
            }
            else
            {
                AddTint(ref z, TintPi, z);
            }
            err = 266;
        }
        return TintToD(z, err, y, x);
    }

    // atan2.c: as_atan2_special, zeros, infinities and NaNs.
    private static double Atan2Special(double y0, double x0)
    {
        ulong iy = (ulong)BitConverter.DoubleToInt64Bits(y0);
        ulong ix = (ulong)BitConverter.DoubleToInt64Bits(x0);
        ulong aiy = iy << 1, aix = ix << 1;
        const ulong inf2 = 0x7ffUL << 53;

        if (aiy >= inf2 || aix >= inf2)
        {
            if (aiy > inf2 || aix > inf2)
            {
                return y0 + x0;
            }
            if (aiy == inf2 && aix == inf2)
            {
                // atan2 (+/-Inf, -Inf) = +/-3pi/4, atan2 (+/-Inf, +Inf) = +/-pi/4
                // finf = {{0x1p-55, 0x1.921fb54442d18p-1}, {0x1p-54, 0x1.2d97c7f3321d2p+1}}
                double lo = (ix >> 63) == 0 ? 2.7755575615628914e-17 : 5.551115123125783e-17;
                double hi = (ix >> 63) == 0 ? 0.7853981633974483 : 2.356194490192345;
                return Math.CopySign(hi, y0) + Math.CopySign(lo, y0);
            }
            if (aix == inf2)
            {
                if (x0 < 0)
                {
                    return Math.CopySign(PiH, y0) + Math.CopySign(PiL, y0);
                }
                return Math.CopySign(0.0, y0);
            }
            return Math.CopySign(PiOver2H, y0) + Math.CopySign(PiOver2L, y0);
        }

        if (aiy == 0 || aix == 0)
        {
            if (aiy == 0 && aix == 0)
            {
                if (ix == 0)
                {
                    return y0;
                }
                return iy == 0 ? PiH + PiL : -PiH - PiL;
            }
            if (aiy == 0)
            {
                if (x0 > 0)
                {
                    return y0 / x0;
                }
                return (iy >> 63) == 0 ? PiH + PiL : -PiH - PiL;
            }
            return y0 > 0 ? PiOver2H + PiOver2L : -PiOver2H - PiOver2L;
        }
        return 0;
    }

    /// <summary>Correctly rounded atan2 (CORE-MATH cr_atan2).</summary>
    internal static double Atan2(double y0, double x0)
    {
        const ulong mask = 0x7fffffffffffffffUL;
        ulong iy = (ulong)BitConverter.DoubleToInt64Bits(y0);
        ulong ix = (ulong)BitConverter.DoubleToInt64Bits(x0);
        ulong aiy = iy & mask;
        if (aiy == 0 || aiy >= 0x7ffUL << 52)
        {
            return Atan2Special(y0, x0);
        }
        ulong aix = ix & mask;
        if (aix == 0 || aix >= 0x7ffUL << 52)
        {
            return Atan2Special(y0, x0);
        }
        double ax = Math.Abs(x0), ay = Math.Abs(y0);
        double x = Math.Max(ax, ay), y = Math.Min(ax, ay);
        ulong sy = iy >> 63, sx = ix >> 63;
        ulong gt = aix < aiy ? 1UL : 0UL;
        ulong dxy = (aix - aiy) ^ (0UL - gt);
        if (dxy >= 53UL << 52)
        {
            return Atan2Accurate(y0, x0);
        }
        double sgn = ((gt ^ sx ^ sy) & 1) == 0 ? 1.0 : -1.0;
        int kw = (int)(sx << 2 | sy << 1 | gt);
        double jjf = y / x + (2 + 1 / 128.0);
        long jt = (BitConverter.DoubleToInt64Bits(jjf) >> (52 - 7)) & 127;
        double fh = Atan2F2[(int)jt * 2 + 1] * sgn;
        double fl = Atan2F2[(int)jt * 2] * sgn;
        fh += Atan2O[kw * 2];
        fl += Atan2O[kw * 2 + 1];
        if (x < 1.1282464849155185e-277) // 0x1p-920
        {
            x *= 8.863311460481781e+276; // 0x1p920
            y *= 8.863311460481781e+276;
        }
        if (x > 4.49423283715579e+307) // 0x1p1022
        {
            if (jt != 0)
            {
                x *= 0.5;
                y *= 0.5;
            }
        }
        double t0 = Atan2T2[(int)jt];
        double zn = Math.FusedMultiplyAdd(-t0, x, y), zd = Math.FusedMultiplyAdd(t0, y, x);
        double z = zn / zd;
        // b = {-0x1.55555555554d2p-2, 0x1.999999860e1cap-3, -0x1.248ad469844a1p-3}
        double z2 = z * z;
        z *= sgn;
        double dz = (z * z2) * (-0.33333333333332604 + z2 * (0.19999999943116925 + z2 * -0.14284292170535642));
        // 0x1.051p-51, 0x1p-90
        double eps = Math.Abs(z) * 4.528712474471952e-16 + 8.077935669463161e-28;
        double rh = FastTwoSum(fh, z, out double zerr);
        double rl = (fl + dz) + zerr;
        double lb = rh + (rl - eps), ub = rh + (rl + eps);
        if (lb != ub)
        {
            double dh = y * t0, dl = Math.FusedMultiplyAdd(y, t0, -dh);
            dh = FastTwoSum(x, dh, out double e);
            double rdh = 1 / dh;
            dl += e;
            double nh = x * t0, nl = Math.FusedMultiplyAdd(x, t0, -nh);
            double dt = y - nh, y1 = dt + nh;
            if (y1 == y)
            {
                nh = FastTwoSum(dt, -nl, out double nl2);
                nl = nl2;
            }
            else
            {
                nh = FastTwoSum(dt, (y - y1) - nl, out double nl2);
                nl = nl2;
            }
            double zh = nh * rdh;
            z2 = zh * zh;
            double zl = rdh * (Math.FusedMultiplyAdd(dh, -zh, nh) + (nl - (nh * rdh) * dl));
            // b2 = {-0x1.5555555555555p-2, 0x1.999999999755ep-3, -0x1.24924883596f8p-3, 0x1.c6f7d73531bc2p-4}
            zl += zh * z2 * ((-0.3333333333333333 + z2 * 0.19999999999974255) +
                             (z2 * z2) * (-0.14285713816496304 + z2 * 0.11107620301764512));
            zh *= sgn;
            zl *= sgn;
            // 0x1.4p-50, 0x1p-51
            eps = 1.1102230246251565e-15 * (Math.Abs(zh) * z2 + 4.440892098500626e-16);
            fh = FastSum(fh, fl, zh, zl, out fl);
            lb = fh + (fl - eps);
            ub = fh + (fl + eps);
            if (lb != ub)
            {
                return Atan2Accurate(y0, x0);
            }
        }
        return ub;
    }
}
