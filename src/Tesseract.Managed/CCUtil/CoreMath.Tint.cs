// Port of CORE-MATH src/binary64/atan2/tint.h (fast 192-bit arithmetic), repository
// https://gitlab.inria.fr/core-math/core-math, commit e2e6db2d8dcbef1d586b0c7f10935822d0958d3e.
// Copyright (c) 2023-2024 Paul Zimmermann and Alexei Sibidanov.
// MIT license, see licenses/CORE-MATH-MIT.txt.
//
// A Tint represents (-1)^Sgn * (H/2^64 + M/2^128 + L/2^192) * 2^Ex. Either H = M = L = 0
// (zero) or the most significant bit of H is 1. The C code passes pointers that may alias;
// here the inputs are passed by value, which gives the same results.
using System;
using System.Numerics;

namespace Tesseract.CCUtil;

internal static partial class CoreMath
{
    // tint.h: tint_t. Hm is the 128-bit value H*2^64 + M (the C member _h).
    private struct Tint
    {
        public UInt128 Hm;
        public ulong L;
        public long Ex;
        public ulong Sgn;

        public Tint(ulong h, ulong m, ulong l, long ex, ulong sgn)
        {
            Hm = new UInt128(h, m);
            L = l;
            Ex = ex;
            Sgn = sgn;
        }

        public readonly ulong H => (ulong)(Hm >> 64);

        public readonly ulong M => (ulong)Hm;
    }

    // tint.h: ZERO, ONE, PI, PI2.
    private static readonly Tint TintZero = new Tint(0, 0, 0, -1076, 0);
    private static readonly Tint TintOne = new Tint(0x8000000000000000UL, 0, 0, 1, 0);
    private static readonly Tint TintPi = new Tint(
        0xc90fdaa22168c234UL, 0xc4c6628b80dc1cd1UL, 0x29024e088a67cc74UL, 2, 0);
    private static readonly Tint TintPi2 = new Tint(
        0xc90fdaa22168c234UL, 0xc4c6628b80dc1cd1UL, 0x29024e088a67cc74UL, 1, 0);

    // tint.h: mul_tint, error below 10 ulps.
    private static void MulTint(ref Tint r, Tint a, Tint b)
    {
        long ex = a.Ex + b.Ex;
        ulong sgn = a.Sgn ^ b.Sgn;

        UInt128 rh = Mul64(a.H, b.H), rm1 = Mul64(a.H, b.M), rm2 = Mul64(a.M, b.H);
        UInt128 rl1 = Mul64(a.H, b.L), rl2 = Mul64(a.M, b.M), rl3 = Mul64(a.L, b.H);
        ulong rH = (ulong)(rh >> 64);
        ulong rM = (ulong)rh;
        ulong rL = (ulong)rm1;
        ulong h = (ulong)(rm1 >> 64);
        rM += h;
        rH += rM < h ? 1UL : 0UL;
        ulong l = (ulong)rm2;
        h = (ulong)(rm2 >> 64);
        rL += l;
        ulong cm = rL < l ? 1UL : 0UL;
        rM += h;
        rH += rM < h ? 1UL : 0UL;
        rl1 = (rl1 >> 64) + (rl2 >> 64) + (rl3 >> 64);
        l = (ulong)rl1;
        cm += (ulong)(rl1 >> 64);
        rL += l;
        cm += rL < l ? 1UL : 0UL;
        rM += cm;
        rH += rM < cm ? 1UL : 0UL;

        if ((rH >> 63) == 0)
        {
            rH = (rH << 1) | (rM >> 63);
            rM = (rM << 1) | (rL >> 63);
            rL <<= 1;
            ex--;
        }
        r.Hm = new UInt128(rH, rM);
        r.L = rL;
        r.Ex = ex;
        r.Sgn = sgn;
    }

    private static bool TintZeroP(Tint a) => a.H == 0;

    private static int CmpU128(UInt128 a, UInt128 b) => (a > b ? 1 : 0) - (a < b ? 1 : 0);

    // tint.h: cmp_tint_abs.
    private static int CmpTintAbs(Tint a, Tint b)
    {
        if (TintZeroP(a))
        {
            return TintZeroP(b) ? 0 : -1;
        }
        if (TintZeroP(b))
        {
            return 1;
        }
        int c = (a.Ex > b.Ex ? 1 : 0) - (a.Ex < b.Ex ? 1 : 0);
        if (c != 0)
        {
            return c;
        }
        c = CmpU128(a.Hm, b.Hm);
        if (c != 0)
        {
            return c;
        }
        return (a.L > b.L ? 1 : 0) - (a.L < b.L ? 1 : 0);
    }

    // tint.h: rshift, shift the significand right by k bits.
    private static void RShift(ref Tint a, Tint b, int k)
    {
        if (k == 0)
        {
            a.Hm = b.Hm;
            a.L = b.L;
        }
        else if (k < 64)
        {
            a.Hm = b.Hm >> k;
            a.L = (ulong)((b.Hm << (64 - k)) | (UInt128)(b.L >> k));
        }
        else if (k == 64)
        {
            a.Hm = b.Hm >> k;
            a.L = (ulong)b.Hm;
        }
        else if (k < 128)
        {
            a.Hm = b.Hm >> k;
            a.L = (ulong)(b.Hm >> (k - 64));
        }
        else if (k < 192)
        {
            a.Hm = UInt128.Zero;
            a.L = (ulong)(b.Hm >> (k - 64));
        }
        else
        {
            a.Hm = UInt128.Zero;
            a.L = 0;
        }
    }

    // tint.h: lshift, shift the significand left by k bits.
    private static void LShift(ref Tint a, Tint b, int k)
    {
        if (k == 0)
        {
            a.Hm = b.Hm;
            a.L = b.L;
        }
        else if (k < 64)
        {
            a.Hm = (b.Hm << k) | (UInt128)(b.L >> (64 - k));
            a.L = b.L << k;
        }
        else if (k == 64)
        {
            a.Hm = (b.Hm << k) | (UInt128)b.L;
            a.L = 0;
        }
        else if (k < 128)
        {
            a.Hm = (b.Hm << k) | ((UInt128)b.L << (k - 64));
            a.L = 0;
        }
        else if (k < 192)
        {
            a.Hm = (UInt128)b.L << (k - 64);
            a.L = 0;
        }
        else
        {
            a.Hm = UInt128.Zero;
            a.L = 0;
        }
    }

    private static ulong Clz192(UInt128 hm, ulong l)
    {
        ulong th = (ulong)(hm >> 64);
        return th != 0
            ? (ulong)BitOperations.LeadingZeroCount(th)
            : (hm != UInt128.Zero ? 64UL + (ulong)BitOperations.LeadingZeroCount((ulong)hm)
                                  : 128UL + (ulong)BitOperations.LeadingZeroCount(l));
    }

    // tint.h: add_tint, error bounded by 2 ulps.
    private static void AddTint(ref Tint r, Tint a, Tint b)
    {
        switch (CmpTintAbs(a, b))
        {
            case 0:
                if ((a.Sgn ^ b.Sgn) != 0)
                {
                    r = TintZero;
                    return;
                }
                r = a;
                r.Ex++;
                return;

            case -1:
                Tint tmp = a;
                a = b;
                b = tmp;
                break;
        }

        Tint t = default;
        ulong sh = (ulong)(a.Ex - b.Ex);
        RShift(ref t, b, (int)sh);

        if ((a.Sgn ^ b.Sgn) != 0)
        {
            t.L = a.L - t.L;
            t.Hm = a.Hm - t.Hm - (t.L > a.L ? UInt128.One : UInt128.Zero);
            ulong ex = Clz192(t.Hm, t.L);
            if (ex <= 1 || sh == 0)
            {
                LShift(ref r, t, (int)ex);
                r.Ex = a.Ex - (long)ex;
            }
            else
            {
                LShift(ref t, b, (int)(ex - sh));
                LShift(ref r, a, (int)ex);
                t.L = r.L - t.L;
                t.Hm = r.Hm - t.Hm - (t.L > r.L ? UInt128.One : UInt128.Zero);
                ulong ex1 = Clz192(t.Hm, t.L);
                LShift(ref r, t, (int)ex1);
                r.Ex = a.Ex - (long)(ex + ex1);
            }
        }
        else
        {
            UInt128 ah = a.Hm;
            ulong al = a.L;
            r.L = al + t.L;
            ulong cl = r.L < al ? 1UL : 0UL;
            r.Hm = ah + t.Hm;
            ulong ch = r.Hm < ah ? 1UL : 0UL;
            r.Hm += (UInt128)cl;
            ch += r.Hm < (UInt128)cl ? 1UL : 0UL;
            if (ch != 0)
            {
                r.Ex = a.Ex + 1;
                r.L = ((ulong)r.Hm << 63) | (r.L >> 1);
                r.Hm = ((UInt128)ch << 127) | (r.Hm >> 1);
            }
            else
            {
                r.Ex = a.Ex;
            }
        }
        r.Sgn = a.Sgn;
    }

    // tint.h: tint_fromd, exact conversion of a finite nonzero double.
    private static void TintFromD(ref Tint a, double x)
    {
        ulong u = (ulong)BitConverter.DoubleToInt64Bits(x);
        a.Sgn = u >> 63;
        ulong ax = u & 0x7fffffffffffffffUL;
        long e = (long)(ax >> 52);
        ulong h;
        if (e != 0)
        {
            a.Ex = e - 0x3fe;
            h = (1UL << 63) | (ax << 11);
        }
        else
        {
            int z = BitOperations.LeadingZeroCount(ax);
            a.Ex = -0x3f2 - z;
            h = ax << z;
        }
        a.Hm = new UInt128(h, 0);
        a.L = 0;
    }

    // tint.h: tint_tod, conversion to double with correct rounding. err = 0 converts an exact
    // double value; otherwise err bounds the error on L in ulps.
    private static double TintToD(Tint a, ulong err, double y, double x)
    {
        if (a.Ex >= 1025)
        {
            return a.Sgn != 0 ? double.NegativeInfinity : double.PositiveInfinity;
        }
        if (a.Ex <= -1074)
        {
            if (a.Ex < -1074)
            {
                return (a.Sgn != 0 ? -double.Epsilon : double.Epsilon) * 0.5;
            }
            bool mid = a.H == (1UL << 63) && a.M == 0 && a.L == 0;
            return (a.Sgn != 0 ? -double.Epsilon : double.Epsilon) * (mid ? 0.5 : 0.75);
        }
        ulong hh = a.H, mm = a.M, ll = a.L;
        long ex = a.Ex;
        ulong low = hh & 0x7ff;
        if (mm == 0 || ~mm == 0)
        {
            if ((mm == 0 && (low == 0 || low == 0x400) && ll < err) ||
                (~mm == 0 && (low == 0x3ff || low == 0x7ff) && ~ll < err))
            {
                // CORE-MATH prints "Unexpected worst-case found" and calls exit(1) here.
                return Atan2Exact(y, x);
            }
        }
        if (ex <= -1022)
        {
            int sh = (int)(-1021 - ex);
            ll = (mm << (64 - sh)) | (ll >> sh) | (ll > 0 ? 1UL : 0UL);
            mm = (hh << (64 - sh)) | (mm >> sh);
            hh >>= sh;
            low = hh & 0x7ff;
            ex += sh;
        }
        double h = hh >> 11;
        double l;
        if (err == 0)
        {
            l = 0;
        }
        else if (low < 0x400)
        {
            l = 0.25;
        }
        else if (low > 0x400)
        {
            l = 0.75;
        }
        else
        {
            l = (mm == 0 && ll == 0) ? 0.5 : 0.75;
        }
        double s = a.Sgn != 0 ? -1.0 : 1.0;
        h = Math.FusedMultiplyAdd(l, s, s * h);
        h *= 2.220446049250313e-16; // 0x1p-52
        // as_ldexp (1.0, ex - 1): add (ex - 1) to the exponent field of 1.0.
        ulong scaleBits = 0x3ff0000000000000UL + ((ulong)(ex - 1) << 52);
        return h * BitConverter.Int64BitsToDouble((long)scaleBits);
    }

    // tint.h: inv_tint, r approximates 1/A.
    private static void InvTint(ref Tint r, Tint aa)
    {
        Tint q = default;
        double a = TintToD(aa, 0, 0, 0);
        bool subnormal = Math.Abs(a) < 2.2250738585072014e-308; // 0x1p-1022
        if (subnormal)
        {
            a *= 9007199254740992.0; // 0x1p53
        }
        TintFromD(ref r, 1.0 / a);
        if (subnormal)
        {
            r.Ex += 53;
        }
        MulTint(ref q, aa, r);
        q.Sgn = 1 - q.Sgn;
        AddTint(ref q, TintOne, q);
        MulTint(ref q, r, q);
        AddTint(ref r, r, q);
    }

    // tint.h: div_tint, r approximates b/a with relative error below 2^-185.53.
    private static void DivTint(ref Tint r, Tint b, Tint a)
    {
        Tint y = default, z = default;
        InvTint(ref y, a);
        MulTint(ref r, y, b);
        MulTint(ref z, a, r);
        z.Sgn = 1 - z.Sgn;
        AddTint(ref z, b, z);
        MulTint(ref z, y, z);
        AddTint(ref r, r, z);
    }

    // tint.h: div_tint_d.
    private static void DivTintD(ref Tint r, double b, double a)
    {
        Tint ta = default, tb = default;
        TintFromD(ref ta, a);
        TintFromD(ref tb, b);
        DivTint(ref r, tb, ta);
    }
}
