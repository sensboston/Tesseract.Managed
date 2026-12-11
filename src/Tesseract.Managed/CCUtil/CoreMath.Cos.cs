// Port of CORE-MATH src/binary64/cos/cos.c (correctly rounded cos for binary64),
// repository https://gitlab.inria.fr/core-math/core-math, commit
// e2e6db2d8dcbef1d586b0c7f10935822d0958d3e.
// Copyright (c) 2026 Paul Zimmermann. MIT license, see licenses/CORE-MATH-MIT.txt.
// The tables and the argument reduction are those of sin.c, see CoreMath.cs.
using System;

namespace Tesseract.CCUtil;

internal static partial class CoreMath
{
    // cos.c: exceptions, hard-to-round cases of the accurate path.
    private static double CosExceptions(double x, double ret)
    {
        double ax = Math.Abs(x);
        if (ax == 1.788139343261721e-07) // 0x1.8000000000009p-23
        {
            return 0.999999999999984 + 1.5323198707391886e-43; // 0x1.fffffffffff7p-1 + 0x1.b56666666666cp-143
        }
        if (ax == 3.5762786865234566e-07) // 0x1.8000000000024p-22
        {
            return 0.999999999999936 + 9.80684717273083e-42; // 0x1.ffffffffffdcp-1 + 0x1.b56666666667ep-137
        }
        if (ax == 7.152557373047027e-07) // 0x1.800000000009p-21
        {
            return 0.9999999999997442 + 6.276382190547788e-40; // 0x1.ffffffffff7p-1 + 0x1.b5666666666c4p-131
        }
        if (ax == 1.0728836059570827e-06) // 0x1.20000000000f3p-20
        {
            return 0.9999999999994245 + 7.14919158892095e-39; // 0x1.fffffffffebcp-1 + 0x1.37642666666fdp-127
        }
        return ret;
    }

    // cos.c: cos_large_accurate, accurate path for 2^-27 <= x.
    private static double CosLargeAccurate(double x)
    {
        ulong k = ReduceLargeAcc(out UInt128 r, out int neg, x);

        r <<= 3;
        UInt128 u2 = MhUU(r, r), u4 = MhUU(u2, u2), u2h = u2 >> 64;

        int sbit = (int)((k >> 12) & 1);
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

        c1u = MhUU(c1u, cr);
        s1u = MhUU(s1u, sr);

        if ((i1 >= 32) ^ (neg != 0))
        {
            c1u += s1u;
        }
        else if (c1u <= s1u)
        {
            c1u = s1u - c1u;
            sbit ^= 1;
        }
        else
        {
            c1u -= s1u;
        }
        double ret = U128ToDouble(c1u, sbit ^ (i1 >= 32 ? 1 : 0));
        ulong d = (ulong)c1u + 5;
        if (d <= 3)
        {
            return CosExceptions(x, ret);
        }
        return ret;
    }

    // cos.c: cr_cos_moderate, fast path for 2^-27 <= x < 2^31.
    private static double CosModerate(double x)
    {
        double k = Math.Round(InvPi * x);
        double rh = Math.FusedMultiplyAdd(k, Pih, x), rl = k * Pil;

        double r = rh + rl;
        double r2 = r * r;
        long j = (long)k;
        int sbit = (int)((j >> 14) & 1);
        int i1 = (int)((j >> 7) & 0x7f), i2 = (int)(j & 0x7f);
        double c1h, c1l, c2h, c2l;
        c1h = MulDD(U1[4 * i1 + 2], U1[4 * i1 + 3], U2[4 * i2 + 2], U2[4 * i2 + 3], out c1l);
        c2h = MulDD(U2[4 * i2], U2[4 * i2 + 1], U1[4 * i1], U1[4 * i1 + 1], out c2l);
        double ch0 = FastSum(c1h, c1l, -c2h, -c2l, out double cl0);
        double sh0 = U1[4 * i1] * U2[4 * i2 + 2] + U1[4 * i1 + 2] * U2[4 * i2];

        // 0x1.55555553068fp-3, 0x1.55555553bfd3p-5
        double sh = r * (1.0 - 0.16666666659950335 * r2);
        double ch = r2 * (-0.5 + 0.041666666655141404 * r2);
        double fh = ch0, fl = cl0 + ch0 * ch - sh0 * sh;
        double sg = sbit == 0 ? 1.0 : -1.0;
        fh = sg * fh;
        fl = sg * fl;
        const double eps = 1.0122043719688889e-19; // 0x1.dep-64
        double lb = fh + (fl - eps), ub = fh + (fl + eps);
        if (ub == lb)
        {
            return lb;
        }
        return CosLargeAccurate(x);
    }

    // cos.c: cr_cos_large, fast path for x >= 2^31.
    private static double CosLarge(double x)
    {
        ulong j = ReduceLarge(out double r, x);

        double r2 = r * r;
        int sbit = (int)(j >> 14);
        int i1 = (int)((j >> 7) & 0x7f), i2 = (int)(j & 0x7f);
        double c1h, c1l, c2h, c2l;
        c1h = MulDD(U1[4 * i1 + 2], U1[4 * i1 + 3], U2[4 * i2 + 2], U2[4 * i2 + 3], out c1l);
        c2h = MulDD(U2[4 * i2], U2[4 * i2 + 1], U1[4 * i1], U1[4 * i1 + 1], out c2l);
        double ch0 = FastSum(c1h, c1l, -c2h, -c2l, out double cl0);
        double sh0 = U1[4 * i1] * U2[4 * i2 + 2] + U1[4 * i1 + 2] * U2[4 * i2];

        // 0x1.921fb54442d18p2, 0x1.4abbcdb6b26d1p5, -0x1.3bd3cc9be45dep4, 0x1.03c1eee483083p6
        double sh = r * (6.283185307179586 - 41.341700961418276 * r2);
        double ch = r2 * (-19.739208802178716 + 64.93938786554104 * r2);
        double fh = ch0, fl = cl0 + ch0 * ch - sh0 * sh;
        double sg = sbit == 0 ? 1.0 : -1.0;
        fh = sg * fh;
        fl = sg * fl;
        const double eps = 1.088437337221776e-19; // 0x1.01p-63
        double lb = fh + (fl - eps), ub = fh + (fl + eps);
        if (lb == ub)
        {
            return lb;
        }
        return CosLargeAccurate(x);
    }

    /// <summary>Correctly rounded cosine (CORE-MATH cr_cos).</summary>
    internal static double Cos(double x)
    {
        double z = Math.Abs(x);
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(z);
        int e = (int)(bits >> 52);

        if (e < 0x3ff - 27)
        {
            // |x| < 2^-27: cos(x) rounds to 1 to nearest.
            return Math.FusedMultiplyAdd(x, -x, 1.0);
        }
        if (e < 0x3ff + 31)
        {
            return CosModerate(z);
        }
        if (e == 0x7ff)
        {
            // NaN keeps its sign and payload with the quiet bit set; Inf gives a quiet NaN.
            ulong xbits = (ulong)BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble((long)(xbits | (1UL << 51)));
        }
        return CosLarge(z);
    }
}
