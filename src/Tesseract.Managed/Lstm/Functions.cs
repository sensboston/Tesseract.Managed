// Port of Tesseract 5.5.5 src/lstm/functions.h.
// The tables are in FunctionsTables.cs, generated from src/lstm/functions.cpp.
// Training-only derivatives (FPrime, GPrime, HPrime, ClipFPrime, ClipGPrime,
// ReluPrime), UnityFunc, IdentityFunc, AccumulateVector and SumVectors are
// not called by recognition and are not ported. SumOuterTransposed is in
// weightmatrix.cpp and is also training only.
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Tesseract.Arch;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>Non-linearity functions and vector helpers for the LSTM layers.</summary>
internal static class Functions
{
    // functions.h: kTableSize.
    internal const int kTableSize = 4096;

    // functions.h: kScaleFactor.
    internal const float kScaleFactor = 256f;

    // functions.h: Tanh.
    internal static float Tanh(float x)
    {
        if (x < 0f)
        {
            return -Tanh(-x);
        }
        if (x >= (kTableSize - 1) / kScaleFactor)
        {
            return 1f;
        }
        x *= kScaleFactor;
        uint index = (uint)x;
        float tanhI0 = FunctionsTables.TanhTable[index];
        float tanhI1 = FunctionsTables.TanhTable[index + 1];
        return tanhI0 + (tanhI1 - tanhI0) * (x - (float)index);
    }

    // functions.h: Logistic.
    internal static float Logistic(float x)
    {
        if (x < 0f)
        {
            return 1f - Logistic(-x);
        }
        if (x >= (kTableSize - 1) / kScaleFactor)
        {
            return 1f;
        }
        x *= kScaleFactor;
        uint index = (uint)x;
        float l0 = FunctionsTables.LogisticTable[index];
        float l1 = FunctionsTables.LogisticTable[index + 1];
        return l0 + (l1 - l0) * (x - (float)index);
    }

    // functions.h: FFunc::operator().
    internal static float FFunc(float x) => Logistic(x);

    // functions.h: GFunc::operator().
    internal static float GFunc(float x) => Tanh(x);

    // functions.h: HFunc::operator().
    internal static float HFunc(float x) => Tanh(x);

    // functions.h: ClipFFunc::operator().
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float ClipFFunc(float x)
    {
        if (x <= 0f)
        {
            return 0f;
        }
        if (x >= 1f)
        {
            return 1f;
        }
        return x;
    }

    // functions.h: ClipGFunc::operator().
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float ClipGFunc(float x)
    {
        if (x <= -1f)
        {
            return -1f;
        }
        if (x >= 1f)
        {
            return 1f;
        }
        return x;
    }

    // functions.h: Relu::operator().
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Relu(float x)
    {
        if (x <= 0f)
        {
            return 0f;
        }
        return x;
    }

    // The scalar activations of the fully connected layers with direct calls in the loop: a Func call through a
    // delegate cannot be inlined by NativeAOT (the JIT removes it with PGO).
    internal static void FuncInplaceClipFFunc(Span<float> inout)
    {
        for (int i = 0; i < inout.Length; ++i)
        {
            inout[i] = ClipFFunc(inout[i]);
        }
    }

    internal static void FuncInplaceClipGFunc(Span<float> inout)
    {
        for (int i = 0; i < inout.Length; ++i)
        {
            inout[i] = ClipGFunc(inout[i]);
        }
    }

    internal static void FuncInplaceRelu(Span<float> inout)
    {
        for (int i = 0; i < inout.Length; ++i)
        {
            inout[i] = Relu(inout[i]);
        }
    }

    // functions.h: FuncInplace.
    internal static void FuncInplace(Span<float> inout, Func<float, float> func)
    {
        for (int i = 0; i < inout.Length; ++i)
        {
            inout[i] = func(inout[i]);
        }
    }

    // functions.h: FuncInplace<FFunc>.
    internal static void FuncInplaceFFunc(Span<float> inout)
    {
        FunctionsSimd.LogisticVector(inout, inout);
    }

    // functions.h: FuncInplace<GFunc>.
    internal static void FuncInplaceGFunc(Span<float> inout)
    {
        FunctionsSimd.TanhVector(inout, inout);
    }

    // functions.h: FuncInplace<HFunc>.
    internal static void FuncInplaceHFunc(Span<float> inout)
    {
        FunctionsSimd.TanhVector(inout, inout);
    }

    // functions.h: FuncMultiply.
    internal static void FuncMultiply(ReadOnlySpan<float> u, ReadOnlySpan<float> v, Span<float> output, Func<float, float> func)
    {
        Debug.Assert(u.Length == v.Length);
        Debug.Assert(v.Length == output.Length);
        for (int i = 0; i < output.Length; ++i)
        {
            output[i] = func(u[i]) * v[i];
        }
    }

    // functions.h: FuncMultiply<HFunc>.
    internal static void FuncMultiplyHFunc(ReadOnlySpan<float> u, ReadOnlySpan<float> v, Span<float> output)
    {
        Debug.Assert(u.Length == v.Length);
        Debug.Assert(v.Length == output.Length);
        if (output.Length == v.Length && output.Overlaps(v))
        {
            for (int i = 0; i < output.Length; ++i)
            {
                output[i] = Tanh(u[i]) * v[i];
            }
            return;
        }
        FunctionsSimd.TanhVector(u, output);
        MultiplyVectorsInPlace(v, output);
    }

    // functions.h: SoftmaxInPlace.
    internal static void SoftmaxInPlace(Span<float> inout)
    {
        if (inout.Length <= 0)
        {
            return;
        }
        const float kMaxSoftmaxActivation = 86f;
        float maxOutput = inout[0];
        for (int i = 1; i < inout.Length; ++i)
        {
            float output = inout[i];
            if (output > maxOutput)
            {
                maxOutput = output;
            }
        }
        float probTotal = 0f;
        for (int i = 0; i < inout.Length; ++i)
        {
            float prob = inout[i] - maxOutput;
            prob = GlibcMath.Expf(Helpers.ClipToRange(prob, -kMaxSoftmaxActivation, 0f));
            probTotal += prob;
            inout[i] = prob;
        }
        if (probTotal > 0f)
        {
            for (int i = 0; i < inout.Length; ++i)
            {
                inout[i] /= probTotal;
            }
        }
    }

    // functions.h: CopyVector.
    internal static void CopyVector(ReadOnlySpan<float> src, Span<float> dest)
    {
        src.CopyTo(dest);
    }

    // functions.h: MultiplyVectorsInPlace.
    internal static void MultiplyVectorsInPlace(ReadOnlySpan<float> src, Span<float> inout)
    {
        FunctionsSimd.MultiplyVectorsInPlace(src, inout);
    }

    // The scalar reference of MultiplyVectorsInPlace (the vector version is bit-equal).
    internal static void MultiplyVectorsInPlaceScalar(ReadOnlySpan<float> src, Span<float> inout)
    {
        Debug.Assert(src.Length == inout.Length);
        for (int i = 0; i < inout.Length; ++i)
        {
            inout[i] *= src[i];
        }
    }

    // functions.h: MultiplyAccumulate.
    internal static void MultiplyAccumulate(ReadOnlySpan<float> u, ReadOnlySpan<float> v, Span<float> output)
    {
        FunctionsSimd.MultiplyAccumulate(u, v, output);
    }

    // The scalar reference of MultiplyAccumulate (the vector version is bit-equal).
    internal static void MultiplyAccumulateScalar(ReadOnlySpan<float> u, ReadOnlySpan<float> v, Span<float> output)
    {
        Debug.Assert(u.Length == v.Length);
        Debug.Assert(v.Length == output.Length);
        for (int i = 0; i < output.Length; ++i)
        {
            output[i] += u[i] * v[i];
        }
    }

    // functions.h: ZeroVector.
    internal static void ZeroVector<T>(Span<T> vec) where T : unmanaged
    {
        vec.Clear();
    }

    // functions.h: ClipVector.
    internal static void ClipVector(Span<float> vec, float lower, float upper)
    {
        FunctionsSimd.ClipVector(vec, lower, upper);
    }

    // The scalar reference of ClipVector (the vector version is bit-equal).
    internal static void ClipVectorScalar(Span<float> vec, float lower, float upper)
    {
        for (int i = 0; i < vec.Length; ++i)
        {
            vec[i] = Helpers.ClipToRange(vec[i], lower, upper);
        }
    }

    // functions.h: CodeInBinary.
    internal static void CodeInBinary(Span<float> vec, int nf)
    {
        if (nf <= 0 || vec.Length < nf)
        {
            return;
        }
        int index = 0;
        float bestScore = vec[0];
        for (int i = 1; i < vec.Length; ++i)
        {
            if (vec[i] > bestScore)
            {
                bestScore = vec[i];
                index = i;
            }
        }
        int mask = 1;
        for (int i = 0; i < nf; ++i)
        {
            vec[i] = (index & mask) != 0 ? 1f : 0f;
            mask *= 2;
        }
    }
}
