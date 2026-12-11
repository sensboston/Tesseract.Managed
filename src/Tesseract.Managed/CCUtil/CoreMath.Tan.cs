// Port of CORE-MATH src/binary64/tan/tan.c (correctly rounded tan for binary64), repository
// https://gitlab.inria.fr/core-math/core-math, commit e2e6db2d8dcbef1d586b0c7f10935822d0958d3e.
// Copyright (c) 2022-2025 Paul Zimmermann and Tom Hubrecht. MIT license, see licenses/CORE-MATH-MIT.txt.
//
// Only exact operations are used: double arithmetic, Math.FusedMultiplyAdd where the C code calls
// __builtin_fma, Math.Floor, bit conversions and UInt128 integer arithmetic. No Math.Tan, Math.Sin
// or Math.Cos. The result is the correctly rounded value, so it does not depend on the platform.
// The floating-point status flags and errno of the C code are not modeled, and the rounding mode
// is taken as to-nearest (the C code branches on fegetround() in subnormalize_dint only).
// The dint64_t functions of the C code take pointers; here the operands a and b are passed by
// value (the C code reads them before it writes the result, so overlap of r with a or b gives
// the same result) and the result and in-place arguments by ref.
using System;
using System.Numerics;

namespace Tesseract.CCUtil;

internal static partial class CoreMath
{
    // tan.c: dint64_t. The number is (-1)^Sgn * (Hi/2^64 + Lo/2^128) * 2^Ex.
    private struct Dint64
    {
        public ulong Hi;
        public ulong Lo;
        public long Ex;
        public ulong Sgn;

        public Dint64(ulong hi, ulong lo, long ex, ulong sgn)
        {
            Hi = hi;
            Lo = lo;
            Ex = ex;
            Sgn = sgn;
        }

        // The union member r (u128).
        public UInt128 R
        {
            readonly get => new UInt128(Hi, Lo);
            set
            {
                Hi = (ulong)(value >> 64);
                Lo = (ulong)value;
            }
        }
    }

    // tan.c: ZERO, ONE, MAGIC.
    private static readonly Dint64 TanZero = new(0x0UL, 0x0UL, -1076, 0UL);
    private static readonly Dint64 TanOne = new(0x8000000000000000UL, 0x0UL, 1, 0UL);
    private static readonly Dint64 TanMagic = new(0x8000000000000000UL, 0x0UL, -10, 0UL);

    private static ulong TanDBits(double d) => unchecked((ulong)BitConverter.DoubleToInt64Bits(d));

    private static double TanDFromBits(ulong b) => BitConverter.Int64BitsToDouble(unchecked((long)b));

    private static ulong TanClz64(ulong x) => (ulong)BitOperations.LeadingZeroCount(x);

    // tan.c: fast_extract.
    private static void TanFastExtract(out long e, out ulong m, double x)
    {
        ulong u = TanDBits(x);
        e = (long)((u >> 52) & 0x7ff);
        m = (u & (~0UL >> 12)) + (e != 0 ? (1UL << 52) : 0UL);
        e -= 0x3fe;
    }

    // tan.c: dint_zero_p.
    private static bool DintZeroP(in Dint64 a) => a.Hi == 0;

    private static int TanCmpI64(long a, long b) => (a > b ? 1 : 0) - (a < b ? 1 : 0);

    private static int TanCmpU128(UInt128 a, UInt128 b) => (a > b ? 1 : 0) - (a < b ? 1 : 0);

    // tan.c: cmp_dint_abs.
    private static int CmpDintAbs(in Dint64 a, in Dint64 b)
    {
        if (DintZeroP(a))
        {
            return DintZeroP(b) ? 0 : -1;
        }
        if (DintZeroP(b))
        {
            return 1;
        }
        int c1 = TanCmpI64(a.Ex, b.Ex);
        return c1 != 0 ? c1 : TanCmpU128(a.R, b.R);
    }

    // tan.c: add_dint.
    private static void AddDint(ref Dint64 r, Dint64 a, Dint64 b)
    {
        if ((a.Hi | a.Lo) == 0)
        {
            r = b;
            return;
        }

        switch (CmpDintAbs(a, b))
        {
            case 0:
                if ((a.Sgn ^ b.Sgn) != 0)
                {
                    r = TanZero;
                    return;
                }
                r = a;
                r.Ex++;
                return;
            case -1:
            {
                Dint64 tmp = a;
                a = b;
                b = tmp;
                break;
            }
        }

        UInt128 A = a.R;
        UInt128 B = b.R;
        ulong k = unchecked((ulong)(a.Ex - b.Ex));
        if (k > 0)
        {
            B = k < 128 ? B >> (int)k : UInt128.Zero;
        }

        UInt128 C;
        ulong sgn = a.Sgn;
        long rEx = a.Ex;

        if ((a.Sgn ^ b.Sgn) != 0)
        {
            C = A - B;
            ulong ch = (ulong)(C >> 64);
            ulong ex = ch != 0 ? TanClz64(ch) : 64 + TanClz64((ulong)C);
            if (ex > 0)
            {
                if (k == 1)
                {
                    C = (A << (int)ex) - (b.R << (int)(ex - 1));
                }
                else
                {
                    C = (A << (int)ex) - (B << (int)ex);
                }
                rEx -= (long)ex;
                ex = TanClz64((ulong)(C >> 64));
            }
            C <<= (int)ex;
            rEx -= (long)ex;
        }
        else
        {
            C = A + B;
            if (C < A)
            {
                C = (UInt128.One << 127) | (C >> 1);
                rEx++;
            }
        }

        r.Ex = rEx;
        r.Sgn = sgn;
        r.R = C;
    }

    // tan.c: mul_dint.
    private static void MulDint(ref Dint64 r, Dint64 a, Dint64 b)
    {
        UInt128 bh = b.Hi;
        UInt128 bl = b.Lo;

        UInt128 m1 = Mul64(a.Hi, (ulong)bl);
        UInt128 m2 = Mul64(a.Lo, (ulong)bh);

        UInt128 rr = Mul64(a.Hi, (ulong)bh);
        rr += (m1 >> 64) + (m2 >> 64);

        ulong ex = (ulong)(rr >> 64) >> 63;
        rr <<= (int)(1 - ex);

        r.Ex = a.Ex + b.Ex + (long)ex - 1;
        r.Sgn = a.Sgn ^ b.Sgn;
        r.R = rr;
    }

    // tan.c: mul_dint_21.
    private static void MulDint21(ref Dint64 r, Dint64 a, Dint64 b)
    {
        UInt128 bh = b.Hi;
        UInt128 hi = Mul64(a.Hi, (ulong)bh);
        UInt128 lo = Mul64(a.Lo, (ulong)bh);

        UInt128 rr = hi;
        rr += lo >> 64;

        ulong ex = (ulong)(rr >> 64) >> 63;
        rr <<= (int)(1 - ex);

        r.Ex = a.Ex + b.Ex + (long)ex - 1;
        r.Sgn = a.Sgn ^ b.Sgn;
        r.R = rr;
    }

    // tan.c: inv_dint.
    private static void InvDint(ref Dint64 r, Dint64 a)
    {
        ulong h = a.Hi;
        int i = (int)((h >> 55) & 0xff);
        ulong t = TanTinv[i];

        // first Newton iteration
        UInt128 e = (UInt128.One << 127) - Mul64(h, t);
        e = (UInt128)t * (e >> 55);
        t += (ulong)(e >> 72);

        // second Newton iteration
        e = (UInt128.One << 127) - Mul64(h, t);
        e = (UInt128)t * (e >> 47);
        t += (ulong)(e >> 80);

        // third Newton iteration
        e = (UInt128.One << 127) - Mul64(h, t);
        e = (UInt128)t * (e >> 31);
        t += (ulong)(e >> 96);

        Dint64 q = default;
        r.Hi = t;
        r.Lo = 0;
        r.Ex = 1 - a.Ex;
        r.Sgn = 1;
        MulDint21(ref q, a, r);
        r.Sgn = 0;
        AddDint(ref q, TanOne, q);
        MulDint(ref q, r, q);
        AddDint(ref r, r, q);
    }

    // tan.c: div_dint.
    private static void DivDint(ref Dint64 r, Dint64 b, Dint64 a)
    {
        InvDint(ref r, a);
        MulDint(ref r, r, b);
    }

    // tan.c: dint_fromd.
    private static void DintFromD(ref Dint64 a, double b)
    {
        TanFastExtract(out long ex, out ulong hi, b);
        a.Ex = ex;
        a.Hi = hi;

        uint t = (uint)TanClz64(a.Hi);

        a.Sgn = b < 0.0 ? 1UL : 0UL;
        a.Hi <<= (int)t;
        a.Ex -= t > 11 ? (long)(t - 12) : 0;
        a.Lo = 0;
    }

    // tan.c: subnormalize_dint (rounding to nearest).
    private static void SubnormalizeDint(ref Dint64 a)
    {
        if (a.Ex > -1023)
        {
            return;
        }

        ulong ex = unchecked((ulong)(-(1011 + a.Ex)));

        ulong hi = a.Hi >> (int)ex;
        ulong md = (a.Hi >> (int)(ex - 1)) & 0x1;
        ulong lo = ((a.Hi & (~0UL >> (int)ex)) != 0 || a.Lo != 0) ? 1UL : 0UL;

        hi += lo != 0 ? md : (hi & md);

        a.Hi = hi << (int)ex;
        a.Lo = 0;

        if (a.Hi == 0)
        {
            a.Ex++;
            a.Hi = 1UL << 63;
        }
    }

    // tan.c: dint_tod.
    private static double DintToD(ref Dint64 a)
    {
        SubnormalizeDint(ref a);

        ulong ru = (a.Hi >> 11) | (0x3ffUL << 52);

        double rd = 0.0;
        if (((a.Hi >> 10) & 0x1) != 0)
        {
            rd += 1.1102230246251565e-16; // 0x1p-53
        }

        if ((a.Hi & 0x3ff) != 0 || a.Lo != 0)
        {
            rd += 5.551115123125783e-17; // 0x1p-54
        }

        if (a.Sgn != 0)
        {
            rd = -rd;
        }

        ru |= a.Sgn << 63;
        double rf = TanDFromBits(ru);
        rf += rd;

        double ef;

        if (a.Ex > -1022)
        {
            if (a.Ex > 1024)
            {
                if (a.Ex == 1025)
                {
                    rf = rf * 2.0;
                    ef = 8.98846567431158e+307; // 0x1p+1023
                }
                else
                {
                    rf = double.MaxValue;
                    ef = double.MaxValue;
                }
            }
            else
            {
                ef = TanDFromBits((((ulong)(a.Ex + 1022)) & 0x7ff) << 52);
            }
        }
        else
        {
            if (a.Ex < -1073)
            {
                if (a.Ex == -1074)
                {
                    rf = rf * 0.5;
                    ef = double.Epsilon; // 0x1p-1074
                }
                else
                {
                    rf = double.Epsilon;
                    ef = double.Epsilon;
                }
            }
            else
            {
                ef = TanDFromBits(1UL << (int)(a.Ex + 1073));
            }
        }

        return rf * ef;
    }

    // tan.c: a_mul.
    private static void TanAMul(out double hi, out double lo, double a, double b)
    {
        hi = a * b;
        lo = Math.FusedMultiplyAdd(a, b, -hi);
    }

    // tan.c: s_mul.
    private static void TanSMul(out double hi, out double lo, double a, double bh, double bl)
    {
        TanAMul(out hi, out lo, a, bh);
        lo = Math.FusedMultiplyAdd(a, bl, lo);
    }

    // tan.c: d_mul.
    private static void TanDMul(out double hi, out double lo, double ah, double al, double bh, double bl)
    {
        TanAMul(out hi, out double s, ah, bh);
        double t = Math.FusedMultiplyAdd(al, bh, s);
        lo = Math.FusedMultiplyAdd(ah, bl, t);
    }

    // tan.c: fast_two_sum.
    private static void TanFastTwoSum(out double hi, out double lo, double a, double b)
    {
        hi = a + b;
        double e = hi - a;
        lo = b - e;
    }

    // tan.c: PSfast.
    private const double TanPSfast0 = 6.283185307179586; // 0x1.921fb54442d18p+2
    private const double TanPSfast1 = 2.4492937487389357e-16; // 0x1.1a62645446203p-52
    private const double TanPSfast2 = -41.34170224039976; // -0x1.4abbce625be53p5
    private const double TanPSfast3 = 81.60524929831949; // 0x1.466bc678d8d63p6
    private const double TanPSfast4 = -76.77083125858339; // -0x1.331554ca19669p6

    // tan.c: PCfast.
    private const double TanPCfast0 = 1.0; // 0x1p+0
    private const double TanPCfast1 = -1.0396311785461432e-23; // -0x1.923015cp-77
    private const double TanPCfast2 = -19.739208802178716; // -0x1.3bd3cc9be45dep4
    private const double TanPCfast3 = 64.93939400729349; // 0x1.03c1f080ad892p6
    private const double TanPCfast4 = -85.41188646817469; // -0x1.55a5c590f9e6ap6

    // tan.c: evalPSfast.
    private static void TanEvalPSfast(out double h, out double l, double xh, double xl, double uh, double ul)
    {
        h = TanPSfast4;
        h = Math.FusedMultiplyAdd(h, uh, TanPSfast3);
        h = Math.FusedMultiplyAdd(h, uh, TanPSfast2);
        TanSMul(out h, out l, h, uh, ul);
        TanFastTwoSum(out h, out double t, TanPSfast0, h);
        l += TanPSfast1 + t;
        TanDMul(out h, out l, h, l, xh, xl);
    }

    // tan.c: evalPCfast.
    private static void TanEvalPCfast(out double h, out double l, double uh, double ul)
    {
        h = TanPCfast4;
        h = Math.FusedMultiplyAdd(h, uh, TanPCfast3);
        h = Math.FusedMultiplyAdd(h, uh, TanPCfast2);
        TanSMul(out h, out l, h, uh, ul);
        TanFastTwoSum(out h, out double t, TanPCfast0, h);
        l += TanPCfast1 + t;
    }

    // tan.c: evalPS.
    private static void TanEvalPS(ref Dint64 Y, Dint64 X, Dint64 X2)
    {
        MulDint21(ref Y, X2, TanPS[5]);
        AddDint(ref Y, Y, TanPS[4]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPS[3]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPS[2]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPS[1]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPS[0]);
        MulDint(ref Y, Y, X);
    }

    // tan.c: evalPC.
    private static void TanEvalPC(ref Dint64 Y, Dint64 X2)
    {
        MulDint21(ref Y, X2, TanPC[5]);
        AddDint(ref Y, Y, TanPC[4]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPC[3]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPC[2]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPC[1]);
        MulDint(ref Y, Y, X2);
        AddDint(ref Y, Y, TanPC[0]);
    }

    // tan.c: normalize.
    private static void TanNormalize(ref Dint64 X)
    {
        if (X.Hi != 0)
        {
            int cnt = (int)TanClz64(X.Hi);
            if (cnt != 0)
            {
                X.Hi = (X.Hi << cnt) | (X.Lo >> (64 - cnt));
                X.Lo <<= cnt;
            }
            X.Ex -= cnt;
        }
        else if (X.Lo != 0)
        {
            int cnt = (int)TanClz64(X.Lo);
            X.Hi = X.Lo << cnt;
            X.Lo = 0;
            X.Ex -= 64 + cnt;
        }
    }

    // tan.c: reduce.
    private static void TanReduce(ref Dint64 X)
    {
        int e = (int)X.Ex;
        UInt128 u;

        if (e <= 1)
        {
            u = Mul64(X.Hi, TanT[1]);
            ulong tiny = (ulong)u;
            X.Lo = (ulong)(u >> 64);
            u = Mul64(X.Hi, TanT[0]);
            X.Lo += (ulong)u;
            X.Hi = (ulong)(u >> 64) + (X.Lo < (ulong)u ? 1UL : 0UL);
            e = (int)X.Ex;
            TanNormalize(ref X);
            e = e - (int)X.Ex;
            if (e != 0)
            {
                X.Lo |= tiny >> (64 - e);
            }
            return;
        }

        int i = (e < 127) ? 0 : (e - 127 + 64 - 1) / 64;
        ulong c0;
        ulong c1;
        ulong c2;
        ulong c3;
        ulong c4;
        u = Mul64(X.Hi, TanT[i + 3]);
        c0 = (ulong)u;
        c1 = (ulong)(u >> 64);
        u = Mul64(X.Hi, TanT[i + 2]);
        c1 += (ulong)u;
        c2 = (ulong)(u >> 64) + (c1 < (ulong)u ? 1UL : 0UL);
        u = Mul64(X.Hi, TanT[i + 1]);
        c2 += (ulong)u;
        c3 = (ulong)(u >> 64) + (c2 < (ulong)u ? 1UL : 0UL);
        u = Mul64(X.Hi, TanT[i]);
        c3 += (ulong)u;
        c4 = (ulong)(u >> 64) + (c3 < (ulong)u ? 1UL : 0UL);

        int f = e - 64 * i;
        ulong tiny2;
        if (f < 64)
        {
            X.Hi = (c4 << f) | (c3 >> (64 - f));
            X.Lo = (c3 << f) | (c2 >> (64 - f));
            tiny2 = (c2 << f) | (c1 >> (64 - f));
        }
        else if (f == 64)
        {
            X.Hi = c3;
            X.Lo = c2;
            tiny2 = c1;
        }
        else
        {
            int g = f - 64;
            u = Mul64(X.Hi, TanT[i + 4]);
            u >>= 64;
            ulong ul = (ulong)u;
            c0 += ul;
            bool carry = c0 < ul;
            c1 += carry ? 1UL : 0UL;
            c2 += (carry && c1 == 0) ? 1UL : 0UL;
            c3 += (carry && c1 == 0 && c2 == 0) ? 1UL : 0UL;
            c4 += (carry && c1 == 0 && c2 == 0 && c3 == 0) ? 1UL : 0UL;
            X.Hi = (c3 << g) | (c2 >> (64 - g));
            X.Lo = (c2 << g) | (c1 >> (64 - g));
            tiny2 = (c1 << g) | (c0 >> (64 - g));
        }
        X.Ex = 0;
        TanNormalize(ref X);
        if (X.Ex < 0)
        {
            X.Lo |= tiny2 >> (int)(64 + X.Ex);
        }
    }

    // tan.c: reduce2.
    private static int TanReduce2(ref Dint64 X)
    {
        if (X.Ex <= -11)
        {
            return 0;
        }
        int sh = (int)(64 - 11 - X.Ex);
        int i = (int)(X.Hi >> sh);
        X.Hi &= (1UL << sh) - 1;
        TanNormalize(ref X);
        return i;
    }

    // tan.c: set_dd.
    private static void TanSetDD(out double h, out double l, ulong c1, ulong c0)
    {
        ulong e;
        ulong f;
        ulong g;
        if (c1 != 0)
        {
            e = TanClz64(c1);
            if (e != 0)
            {
                c1 = (c1 << (int)e) | (c0 >> (int)(64 - e));
                c0 <<= (int)e;
            }
            f = 0x3fe - e;
            h = TanDFromBits((f << 52) | ((c1 << 1) >> 12));
            c0 = (c1 << 53) | (c0 >> 11);
            if (c0 != 0)
            {
                g = TanClz64(c0);
                if (g != 0)
                {
                    c0 <<= (int)g;
                }
                l = TanDFromBits(((f - 53 - g) << 52) | ((c0 << 1) >> 12));
            }
            else
            {
                l = 0;
            }
        }
        else if (c0 != 0)
        {
            e = TanClz64(c0);
            f = unchecked(0x3fe - 64 - e);
            c0 = (e == 63) ? 0 : c0 << (int)(e + 1);
            h = TanDFromBits((f << 52) | (c0 >> 12));
            c0 <<= 52;
            if (c0 != 0)
            {
                g = TanClz64(c0);
                c0 <<= (int)(g + 1);
                l = TanDFromBits(unchecked((f - 53 - g) << 52) | (c0 >> 12));
            }
            else
            {
                l = 0;
            }
        }
        else
        {
            h = 0;
            l = 0;
        }
    }

    // tan.c: reduce_fast.
    private static int TanReduceFast(out double h, out double l, double x)
    {
        if (x <= 6.283185307179585) // 0x1.921fb54442d17p+2, x < 2*pi
        {
            // CH = 0x1.45f306dc9c883p-3, CL = -0x1.6b01ec5417056p-57
            TanAMul(out h, out l, 0.15915494309189535, x);
            l = Math.FusedMultiplyAdd(-9.839338337591243e-18, x, l);
        }
        else
        {
            ulong tu = TanDBits(x);
            int e = (int)((tu >> 52) & 0x7ff);
            ulong m = (1UL << 52) | (tu & 0xfffffffffffffUL);
            ulong c0;
            ulong c1;
            ulong c2;
            UInt128 u;
            UInt128 v;
            if (e <= 1074)
            {
                v = Mul64(m, TanT[2]);
                u = Mul64(m, TanT[1]);
                c0 = (ulong)u + (ulong)(v >> 64);
                c1 = (ulong)(u >> 64) + (c0 < (ulong)u ? 1UL : 0UL);
                u = Mul64(m, TanT[0]);
                c1 += (ulong)u;
                c2 = (ulong)(u >> 64) + (c1 < (ulong)u ? 1UL : 0UL);
                e = 1075 - e;
            }
            else
            {
                int i = (e - 1138 + 63) / 64;
                v = Mul64(m, TanT[i + 3]);
                u = Mul64(m, TanT[i + 2]);
                c0 = (ulong)u + (ulong)(v >> 64);
                c1 = (ulong)(u >> 64) + (c0 < (ulong)u ? 1UL : 0UL);
                u = Mul64(m, TanT[i + 1]);
                c1 += (ulong)u;
                c2 = (ulong)(u >> 64) + (c1 < (ulong)u ? 1UL : 0UL);
                u = Mul64(m, TanT[i]);
                c2 += (ulong)u;
                e = 1139 + (i << 6) - e;
            }
            if (e == 64)
            {
                c0 = c1;
                c1 = c2;
            }
            else
            {
                c0 = (c1 << (64 - e)) | (c0 >> e);
                c1 = (c2 << (64 - e)) | (c1 >> e);
            }
            TanSetDD(out h, out l, c1, c0);
        }

        double id = Math.Floor(h * 2048.0); // 0x1p11
        h = Math.FusedMultiplyAdd(id, -0.00048828125, h); // -0x1p-11
        return (int)id;
    }

    // tan.c: fast_div.
    private static void TanFastDiv(out double h, out double l, double bh, double bl, double ah, double al)
    {
        double y = 1.0 / ah;
        h = bh * y;
        double eh = Math.FusedMultiplyAdd(ah, -h, bh);
        double el = Math.FusedMultiplyAdd(al, -h, bl);
        l = y * (eh + el);
    }

    // tan.c: tan_fast.
    private static double TanFast(out double h, out double l, double x)
    {
        bool neg = x < 0;
        int isTan = 1;
        double absx = neg ? -x : x;

        int i = TanReduceFast(out h, out l, absx);

        i &= 0x3ff;

        isTan ^= i >> 9;
        neg ^= ((i >> 9) & 1) != 0;
        i &= 0x1ff;

        if ((i & 0x100) != 0)
        {
            isTan = isTan == 0 ? 1 : 0;
            i = 0x1ff - i;
            h = 0.00048828125 - h; // 0x1p-11
            l = -l;
        }

        if (i == 0 && h < 7.275957614183426e-12) // 0x1p-37
        {
            return 1.0;
        }

        h -= TanSC[3 * i];
        TanFastTwoSum(out h, out l, h, l);
        TanAMul(out double uh, out double ul, h, h);
        ul = Math.FusedMultiplyAdd(h + h, l, ul);
        TanEvalPSfast(out double sh, out double sl, h, l, uh, ul);
        TanEvalPCfast(out double ch, out double cl, uh, ul);

        TanSMul(out double sh0, out double sl0, TanSC[3 * i + 2], sh, sl);
        TanSMul(out double ch0, out double cl0, TanSC[3 * i + 1], ch, cl);
        TanFastTwoSum(out double h1, out double l1, ch0, sh0);
        l1 += sl0 + cl0;

        TanSMul(out ch, out cl, TanSC[3 * i + 2], ch, cl);
        TanSMul(out sh, out sl, TanSC[3 * i + 1], sh, sl);
        TanFastTwoSum(out double h2, out double l2, ch, -sh);
        l2 += cl - sl;

        if (isTan != 0)
        {
            TanFastDiv(out h, out l, h1, l1, h2, l2);
        }
        else
        {
            TanFastDiv(out h, out l, h2, l2, h1, l1);
        }

        double sgn = neg ? -1.0 : 1.0;
        h *= sgn;
        l *= sgn;
        return h * 1.4928955695357043e-20; // 0x1.1ap-66
    }

    // tan.c: tan_accurate.
    private static double TanAccurate(double x)
    {
        double absx = (x > 0) ? x : -x;

        Dint64 X = default;
        DintFromD(ref X, absx);

        TanReduce(ref X);

        int isTan = 1;
        bool neg = x < 0;

        int i = TanReduce2(ref X);

        i &= 0x3ff;

        if ((i & 0x200) != 0)
        {
            isTan = 0;
            neg = !neg;
            i &= 0x1ff;
        }

        if ((i & 0x100) != 0)
        {
            isTan = isTan == 0 ? 1 : 0;
            X.Sgn = 1;
            AddDint(ref X, TanMagic, X);
            i = 0x1ff - i;
        }

        Dint64 U = default;
        Dint64 V = default;
        Dint64 X2 = default;
        MulDint(ref X2, X, X);
        TanEvalPC(ref U, X2);
        TanEvalPS(ref V, X, X2);

        Dint64 Sin = default;
        Dint64 UU = default;
        Dint64 VV = default;
        MulDint(ref UU, TanS[i], U);
        MulDint(ref VV, TanC[i], V);
        AddDint(ref Sin, UU, VV);

        Dint64 Cos = default;
        MulDint(ref U, TanC[i], U);
        MulDint(ref V, TanS[i], V);
        V.Sgn = 1 - V.Sgn;
        AddDint(ref Cos, U, V);

        if (isTan != 0)
        {
            DivDint(ref U, Sin, Cos);
        }
        else
        {
            DivDint(ref U, Cos, Sin);
        }

        ulong err = 86;
        ulong hi0;
        ulong hi1;
        ulong lo0;
        ulong lo1;
        lo0 = U.Lo - err;
        hi0 = U.Hi - (lo0 > U.Lo ? 1UL : 0UL);
        lo1 = U.Lo + err;
        hi1 = U.Hi + (lo1 < U.Lo ? 1UL : 0UL);
        if ((hi0 >> 10) != (hi1 >> 10))
        {
            // exceptions[2][3] of tan.c
            double ax = Math.Abs(x);
            if (ax == 4.470348358154178e-07) // 0x1.dffffffffff1fp-22
            {
                return (x > 0) ? 4.4703483581544753e-07 + 2.6469779601696883e-23
                    : -4.4703483581544753e-07 - 2.6469779601696883e-23;
            }
            if (ax == 8.940696716307641e-07) // 0x1.dfffffffffc7cp-21
            {
                return (x > 0) ? 8.940696716310023e-07 + -7.828575563803332e-45
                    : -8.940696716310023e-07 - -7.828575563803332e-45;
            }
        }

        if (neg)
        {
            U.Sgn = 1 - U.Sgn;
        }

        return DintToD(ref U);
    }

    /// <summary>Correctly rounded tan (CORE-MATH cr_tan).</summary>
    internal static double Tan(double x)
    {
        ulong tu = TanDBits(x);
        int e = (int)((tu >> 52) & 0x7ff);

        if (e == 0x7ff)
        {
            if ((tu << 1) == 0x7ffUL << 53)
            {
                return x - x;
            }
            return x + x;
        }

        ulong ux = tu & 0x7fffffffffffffffUL;
        if (ux <= 0x3e4d12ed0af1a27eUL)
        {
            if (x == 0)
            {
                return x;
            }
            return Math.FusedMultiplyAdd(x, 5.551115123125783e-17, x); // 0x1p-54
        }

        double err = TanFast(out double h, out double l, x);
        double left = h + (l - err);
        double right = h + (l + err);
        if (left == right)
        {
            return left;
        }

        return TanAccurate(x);
    }
}
