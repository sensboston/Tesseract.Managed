// The kernels that one loaded network uses: the float dot product and the int8 matrix
// kernel. Upstream (src/arch/simddetect.cpp) keeps this choice in process-wide variables
// that every call of SIMDDetect::Update() rewrites. Here the choice is made once when a
// network is loaded, and the result is an object that never changes. The weight matrices
// keep a reference to it, so engines that share a network, or that run beside each other
// with different networks, never see each other's selection.
//
// SimdDetect.Update() and the static fields of SimdDetect and IntSimdMatrix stay for the
// unit tests; the recognition path does not read them (Current is read only when a weight
// matrix is made without an explicit set, which the tests do).
using System;
using System.Diagnostics;
using Tesseract.CCUtil;

namespace Tesseract.Arch;

/// <summary>An immutable choice of the float dot product kernel and the int8 matrix kernel.</summary>
internal sealed class KernelSet
{
    private readonly SimdDetect.DotProductFunction dotProduct;

    // True when dotProduct is FloatSimdKernels.DotProductFma: RowDotProducts then calls it directly, not through the delegate.
    private readonly bool isFma;

    private KernelSet(SimdDetect.DotProductFunction dotProduct, IntSimdMatrix? intKernel, string method, bool isFma = false)
    {
        this.dotProduct = dotProduct;
        this.isFma = isFma;
        IntKernel = intKernel;
        Method = method;
    }

    /// <summary>The int8 kernel; null selects the generic int8 path.</summary>
    internal IntSimdMatrix? IntKernel { get; }

    /// <summary>The name of the method in use, the value that the parameter dotproduct takes after the selection.</summary>
    internal string Method { get; }

    /// <summary>The set that the static fields of SimdDetect and IntSimdMatrix describe now (for the unit tests).</summary>
    internal static KernelSet Current => new KernelSet(SimdDetect.DotProduct, IntSimdMatrix.intSimdMatrix, SimdDetect.dotproduct);

    /// <summary>The float dot product of two vectors (simddetect.h: DotProduct).</summary>
    internal float DotProduct(ReadOnlySpan<float> u, ReadOnlySpan<float> v) => dotProduct(u, v);

    /// <summary>The dot product function itself.</summary>
    internal SimdDetect.DotProductFunction DotProductFunction => dotProduct;

    /// <summary>The dot product of each of numRows rows of w (simddetect.h: RowDotProducts).</summary>
    internal void RowDotProducts(ReadOnlySpan<float> w, int wStride, int numRows, ReadOnlySpan<float> u, Span<float> v)
    {
        Debug.Assert(v.Length >= numRows);
        int n = u.Length;
        Span<float> results = v.Slice(0, numRows);
        int offset = 0;
        if (isFma)
        {
            for (int i = 0; i < results.Length; ++i, offset += wStride)
            {
                results[i] = FloatSimdKernels.DotProductFma(w.Slice(offset, n), u);
            }
            return;
        }
        SimdDetect.DotProductFunction dot = dotProduct;
        for (int i = 0; i < results.Length; ++i, offset += wStride)
        {
            results[i] = dot(w.Slice(offset, n), u);
        }
    }

    /// <summary>
    /// Makes the set for a value of the parameter dotproduct (simddetect.cpp: SIMDDetect::Update): "auto" picks the
    /// best kernels of the machine (the environment variables TESSERACT_MANAGED_DOTPRODUCT and
    /// TESSERACT_MANAGED_INTSIMD override it), "generic" is the generic sum and the generic int8 path, "native" and
    /// "std::inner_product" are the exact sequential sum with the int8 kernels, a kernel name selects that kernel.
    /// An unsupported value is ignored with a warning and gives the same set as "auto" (upstream keeps the selection that the
    /// constructor of SIMDDetect made).
    /// </summary>
    internal static KernelSet Select(string? dotproduct)
    {
        dotproduct ??= "auto";
        if (dotproduct == "auto")
        {
            FloatSimdKernels.Kernel? best = FloatSimdKernels.SelectBest();
            return Make(best, true, best != null ? best.Name : "generic");
        }
        if (dotproduct == "generic")
        {
            return Make(null, false, "generic");
        }
        if (dotproduct == "native" || dotproduct == "std::inner_product")
        {
            // Both have the order of additions of DotProductGeneric.
            return Make(null, true, dotproduct);
        }
        FloatSimdKernels.Kernel? named = FloatSimdKernels.Find(dotproduct);
        if (named != null)
        {
            // simddetect.cpp: "sse" and "avx" go with intSimdMatrixSSE. The int8 sums are exact, so the faster 128 bit
            // kernel ssse3 (or sse41, the port of intSimdMatrixSSE, without SSSE3) gives the same results.
            IntSimdMatrix? sse = (named.Name == "sse" || named.Name == "avx") ? (IntSimdMatrix.FindKernel("ssse3") ?? IntSimdMatrix.FindKernel("sse41")) : null;
            return sse != null ? new KernelSet(named.Function, sse, named.Name) : Make(named, true, named.Name);
        }
        TessLog.TPrintf("Warning, ignoring unsupported config variable value: dotproduct=" + dotproduct + "\n");
        TessLog.TPrintf("Supported values for dotproduct: " + SimdDetect.SupportedValues() + ".\n");
        // Upstream leaves the selection as it was; at load time that is the one the SIMDDetect constructor made, "auto".
        FloatSimdKernels.Kernel? fallback = FloatSimdKernels.SelectBest();
        return Make(fallback, true, fallback != null ? fallback.Name : "generic");
    }

    private static KernelSet Make(FloatSimdKernels.Kernel? kernel, bool useIntKernel, string method)
    {
        return new KernelSet(kernel != null ? kernel.Function : global::Tesseract.Arch.DotProduct.DotProductGeneric,
                             useIntKernel ? IntSimdMatrix.SelectBest() : null, method,
                             kernel != null && kernel.Name == "fma");
    }
}
