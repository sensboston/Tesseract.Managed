// Port of Arm optimized-routines math/scalar/ha/expf.c and exp2f_data.c (N = 32),
// commit 414526d7a12976a70f882082ed25d8c8752fea35, under the MIT license.
// Copyright (c) 2017-2026, Arm Limited. See licenses/Arm-expf-MIT.txt.
// This is the algorithm and table used by glibc 2.39 e_expf.c/e_exp2f_data.c.
// glibc has two builds of it on x86_64, and its IFUNC picks one by the CPU: the FMA build (used when FMA and AVX2 are
// usable), where the compiler contracts z + SHIFT and z - kd into fused multiply-adds, and the plain build (sse2,
// every other x86_64 CPU), where every operation rounds on its own. Expf takes the build of the machine. Other CPUs
// (arm64) use the fused arithmetic, as glibc does there. Only double arithmetic and bit operations are used, never
// System.Math for exp.
using System;
using System.Runtime.Intrinsics.X86;

namespace Tesseract.CCUtil;

/// <summary>Exact ports of the single-precision functions of glibc 2.39 (Arm optimized-routines algorithms).</summary>
internal static partial class GlibcMath
{
    // exp2f_data.c: tab[i] = uint(2^(i/N)) - (i << 52-BITS).
    private static readonly ulong[] Tab =
    {
        0x3ff0000000000000UL, 0x3fefd9b0d3158574UL, 0x3fefb5586cf9890fUL, 0x3fef9301d0125b51UL,
        0x3fef72b83c7d517bUL, 0x3fef54873168b9aaUL, 0x3fef387a6e756238UL, 0x3fef1e9df51fdee1UL,
        0x3fef06fe0a31b715UL, 0x3feef1a7373aa9cbUL, 0x3feedea64c123422UL, 0x3feece086061892dUL,
        0x3feebfdad5362a27UL, 0x3feeb42b569d4f82UL, 0x3feeab07dd485429UL, 0x3feea47eb03a5585UL,
        0x3feea09e667f3bcdUL, 0x3fee9f75e8ec5f74UL, 0x3feea11473eb0187UL, 0x3feea589994cce13UL,
        0x3feeace5422aa0dbUL, 0x3feeb737b0cdc5e5UL, 0x3feec49182a3f090UL, 0x3feed503b23e255dUL,
        0x3feee89f995ad3adUL, 0x3feeff76f2fb5e47UL, 0x3fef199bdd85529cUL, 0x3fef3720dcef9069UL,
        0x3fef5818dcfba487UL, 0x3fef7c97337b9b5fUL, 0x3fefa4afa2a490daUL, 0x3fefd0765b6e4540UL,
    };

    // exp2f_data.c: shift = 0x1.8p+52.
    private const double Shift = 6755399441055744.0;

    // exp2f_data.c: invln2_scaled = 0x1.71547652b82fep+0 * N.
    private const double InvLn2Scaled = 46.16624130844683;

    // exp2f_data.c: poly_scaled[0] = 0x1.c6af84b912394p-5 / N / N / N.
    private const double C0 = 1.6938359250920212e-06;

    // exp2f_data.c: poly_scaled[1] = 0x1.ebfce50fac4f3p-3 / N / N.
    private const double C1 = 0.00023459809789509004;

    // exp2f_data.c: poly_scaled[2] = 0x1.62e42ff0c52d6p-1 / N.
    private const double C2 = 0.021660849396613134;

    // expf.c: top12.
    private static uint Top12(float x)
    {
        return (uint)BitConverter.SingleToInt32Bits(x) >> 20;
    }

    // expf.c: top12(88.0f) & 0x7ff and top12(INFINITY) & 0x7ff.
    private const uint Top12ExpArg = (0x42b00000u >> 20) & 0x7ffu;
    private const uint Top12Inf = (0x7f800000u >> 20) & 0x7ffu;

    // expf.c: log(0x1p128) and log(0x1p-150) as the float literals
    // 0x1.62e42ep6f and -0x1.9fe368p6f.
    private const float OverflowArg = 88.72283172607422f;
    private const float UnderflowArg = -103.97207641601562f;

    // expf.c: __expf. On x86_64, the FMA build when FMA and AVX2 are usable (the IFUNC of glibc), the plain build
    // otherwise. On other CPUs, the fused build, which is what glibc gives there.
    internal static float Expf(float x)
    {
        bool fused = !X86Base.IsSupported || (Fma.IsSupported && Avx2.IsSupported);
        return ExpfWith(x, fused);
    }

    // expf.c: __expf with the arithmetic of one build. fused: the FMA build, plain: the sse2 build.
    private static float ExpfWith(float x, bool fused)
    {
        uint abstop = Top12(x) & 0x7ffu;
        if (abstop >= Top12ExpArg)
        {
            // |x| >= 88 or x is nan.
            if (BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(float.NegativeInfinity))
            {
                return 0f;
            }
            if (abstop >= Top12Inf)
            {
                // x + x in C. Built explicitly so that NaN payloads survive
                // whatever the runtime does with NaN addition.
                uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(x));
                if ((bits & 0x7fffffffu) == 0x7f800000u)
                {
                    return x;
                }
                return BitConverter.Int32BitsToSingle(unchecked((int)(bits | 0x00400000u)));
            }
            if (x > OverflowArg)
            {
                return float.PositiveInfinity;
            }
            if (x < UnderflowArg)
            {
                return 0f;
            }
        }
        double xd = x;
        // z = InvLn2Scaled * xd: rounded in the plain build, fused into the next operation in the FMA build.
        double z = InvLn2Scaled * xd;
        double kd = fused ? Math.FusedMultiplyAdd(InvLn2Scaled, xd, Shift) : z + Shift;
        ulong ki = (ulong)BitConverter.DoubleToInt64Bits(kd);
        double kdRounded = kd - Shift;
        double r = fused ? Math.FusedMultiplyAdd(InvLn2Scaled, xd, -kdRounded) : z - kdRounded;
        ulong t = Tab[ki % 32UL] + (ki << 47);
        double s = BitConverter.Int64BitsToDouble((long)t);
        double zPoly = fused ? Math.FusedMultiplyAdd(C0, r, C1) : C0 * r + C1;
        double r2 = r * r;
        double y1 = fused ? Math.FusedMultiplyAdd(C2, r, 1.0) : C2 * r + 1.0;
        double y = fused ? Math.FusedMultiplyAdd(zPoly, r2, y1) : zPoly * r2 + y1;
        y *= s;
        return (float)y;
    }
}
