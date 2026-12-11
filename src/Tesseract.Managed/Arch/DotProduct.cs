// Port of Tesseract 5.5.5 src/arch/dotproduct.cpp and src/arch/dotproduct.h.
// DotProductGeneric is in src/arch/simddetect.cpp. Its loop is the same as
// DotProductNative in dotproduct.cpp. The SIMD variants (AVX, AVX512, FMA,
// SSE, NEON) are in FloatSimdKernels.cs (M6.2).
using System;
using System.Diagnostics;

namespace Tesseract.Arch;

/// <summary>Scalar dot product with the generic summation order.</summary>
internal static class DotProduct
{
    // simddetect.cpp: DotProductGeneric. dotproduct.cpp: DotProductNative has the same loop.
    internal static float DotProductGeneric(ReadOnlySpan<float> u, ReadOnlySpan<float> v)
    {
        Debug.Assert(u.Length == v.Length);
        float total = 0f;
        for (int k = 0; k < u.Length; ++k)
        {
            total += u[k] * v[k];
        }
        return total;
    }
}
