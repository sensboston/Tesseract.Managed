// Port of Tesseract 5.5.5 src/arch/simddetect.h and src/arch/simddetect.cpp.
// Only the selection point is ported. The float dot product kernels
// (FloatSimdKernels) and the int8 matrix kernels (IntSimdMatrix) are selected
// here: dotproduct "auto" picks the best kernels of the machine, "generic"
// forces the generic float sum and the generic int8 path. The CPU detection is
// done by the Is*Supported properties of System.Runtime.Intrinsics in
// IntSimdMatrix.AvailableKernels and FloatSimdKernels.AvailableKernels.
// CrossDotProducts is only used by training and is not ported.
using System;
using System.Diagnostics;
using Tesseract.CCUtil;
using Tesseract.Lstm;

namespace Tesseract.Arch;

/// <summary>Selection point for the dot product and vector functions.</summary>
internal static class SimdDetect
{
    // simddetect.h: DotProductFunction.
    internal delegate float DotProductFunction(ReadOnlySpan<float> u, ReadOnlySpan<float> v);

    // simddetect.h: VectorFunction.
    internal delegate void VectorFunction(ReadOnlySpan<float> input, Span<float> output);

    // simddetect.h: FloatToInt8Function.
    internal delegate void FloatToInt8Function(ReadOnlySpan<float> input, Span<sbyte> output);

    // simddetect.h: RowDotProductsFunction.
    internal delegate void RowDotProductsFunction(ReadOnlySpan<float> w, int wStride, int numRows, ReadOnlySpan<float> u, Span<float> v);

    // simddetect.cpp: dotproduct (STRING_VAR).
    internal static string dotproduct = "auto";

    // simddetect.h: DotProduct.
    internal static DotProductFunction DotProduct = DotProductGeneric;

    // simddetect.h: TanhVector.
    internal static readonly VectorFunction TanhVector = FunctionsSimd.TanhVector;

    // simddetect.h: LogisticVector.
    internal static readonly VectorFunction LogisticVector = FunctionsSimd.LogisticVector;

    // simddetect.h: FloatToInt8Vector.
    internal static readonly FloatToInt8Function FloatToInt8Vector = FunctionsSimd.FloatToInt8Vector;

    // simddetect.h: RowDotProducts.
    internal static readonly RowDotProductsFunction RowDotProducts = RowDotProductsGeneric;

    // simddetect.cpp: DotProductGeneric.
    private static float DotProductGeneric(ReadOnlySpan<float> u, ReadOnlySpan<float> v)
    {
        return global::Tesseract.Arch.DotProduct.DotProductGeneric(u, v);
    }

    // simddetect.cpp: TanhVectorGeneric.
    internal static void TanhVectorGeneric(ReadOnlySpan<float> input, Span<float> output)
    {
        Debug.Assert(input.Length == output.Length);
        for (int i = 0; i < output.Length; ++i)
        {
            output[i] = Functions.Tanh(input[i]);
        }
    }

    // simddetect.cpp: LogisticVectorGeneric.
    internal static void LogisticVectorGeneric(ReadOnlySpan<float> input, Span<float> output)
    {
        Debug.Assert(input.Length == output.Length);
        for (int i = 0; i < output.Length; ++i)
        {
            output[i] = Functions.Logistic(input[i]);
        }
    }

    // simddetect.cpp: FloatToInt8VectorGeneric.
    internal static void FloatToInt8VectorGeneric(ReadOnlySpan<float> input, Span<sbyte> output)
    {
        Debug.Assert(input.Length == output.Length);
        for (int i = 0; i < output.Length; ++i)
        {
            output[i] = (sbyte)Helpers.IntCastRounded(Helpers.ClipToRange(input[i] * 127f, -127f, 127f));
        }
    }

    // simddetect.cpp: RowDotProductsGeneric.
    private static void RowDotProductsGeneric(ReadOnlySpan<float> w, int wStride, int numRows, ReadOnlySpan<float> u, Span<float> v)
    {
        Debug.Assert(v.Length >= numRows);
        for (int i = 0; i < numRows; ++i)
        {
            v[i] = DotProduct(w.Slice(i * wStride, u.Length), u);
        }
    }

    // The values of dotproduct that this machine supports, for the warning.
    internal static string SupportedValues()
    {
        string text = "auto generic native";
        foreach (FloatSimdKernels.Kernel k in FloatSimdKernels.AvailableKernels)
        {
            text += " " + k.Name;
        }
        return text + " std::inner_product";
    }

    // simddetect.cpp: SIMDDetect::Update, for the unit tests: makes the KernelSet of the value in dotproduct, publishes
    // it in the static fields (DotProduct, IntSimdMatrix.intSimdMatrix) and sets dotproduct to the method in use. The
    // engine does not call it: a loaded network keeps its own KernelSet (see KernelSet).
    internal static void Update()
    {
        KernelSet set = KernelSet.Select(dotproduct);
        DotProduct = set.DotProductFunction;
        IntSimdMatrix.intSimdMatrix = set.IntKernel;
        dotproduct = set.Method;
    }
}
