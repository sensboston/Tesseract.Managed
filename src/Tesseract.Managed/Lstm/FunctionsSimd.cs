// Vector versions of the element-wise helpers of Functions.cs and of FloatToInt8Vector
// (functions.h: Tanh, Logistic, MultiplyVectorsInPlace, MultiplyAccumulate, ClipVector,
// simddetect.cpp: FloatToInt8VectorGeneric). They are not an upstream port: upstream has
// SIMD versions of these only for some targets, with other rounding.
//
// Exactness: every element goes through exactly the same IEEE single precision operations,
// in the same order, as the scalar code (Functions.Tanh, Functions.Logistic, Helpers.ClipToRange,
// Helpers.IntCastRounded). A multiply and an add are never fused (the operators of the vector
// types are separate instructions), the table index is the truncation of the same product, and
// the sign handling is a select on the same comparison (x < 0), so the results are bit-equal to
// the scalar code for every input, including negative zero, the table boundaries and values
// far outside the table. NaN is not a valid input of the recognizer and is not treated.
// The scalar code stays the reference; the tail of every loop is scalar code.
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>Bit-exact vector versions of the activation functions and vector helpers.</summary>
internal static class FunctionsSimd
{
    // functions.h: (kTableSize - 1) / kScaleFactor, the first x that gives 1.
    private const float Limit = (Functions.kTableSize - 1) / Functions.kScaleFactor;

    // The largest table index that is read as the lower neighbour (the upper one is index + 1).
    private const float MaxIndex = Functions.kTableSize - 2;

    // The sign bit of a float.
    private const float SignBit = -0.0f;

    // functions.h: FuncInplace<GFunc> and FuncInplace<HFunc>: output[i] = Tanh(input[i]).
    // input and output may be the same span.
    internal static void TanhVector(ReadOnlySpan<float> input, Span<float> output)
    {
        Debug.Assert(input.Length == output.Length);
        int n = output.Length;
        int i = 0;
        ref float pi = ref MemoryMarshal.GetReference(input);
        ref float po = ref MemoryMarshal.GetReference(output);
        float[] table = FunctionsTables.TanhTable;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + 8 <= n; i += 8)
            {
                Table256(ref pi, ref po, i, table, true);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 4 <= n; i += 4)
            {
                Table128(ref pi, ref po, i, table, true);
            }
        }
        for (; i < n; ++i)
        {
            Unsafe.Add(ref po, i) = Functions.Tanh(Unsafe.Add(ref pi, i));
        }
    }

    // functions.h: FuncInplace<FFunc>: output[i] = Logistic(input[i]). input and output may be
    // the same span.
    internal static void LogisticVector(ReadOnlySpan<float> input, Span<float> output)
    {
        Debug.Assert(input.Length == output.Length);
        int n = output.Length;
        int i = 0;
        ref float pi = ref MemoryMarshal.GetReference(input);
        ref float po = ref MemoryMarshal.GetReference(output);
        float[] table = FunctionsTables.LogisticTable;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + 8 <= n; i += 8)
            {
                Table256(ref pi, ref po, i, table, false);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 4 <= n; i += 4)
            {
                Table128(ref pi, ref po, i, table, false);
            }
        }
        for (; i < n; ++i)
        {
            Unsafe.Add(ref po, i) = Functions.Logistic(Unsafe.Add(ref pi, i));
        }
    }

    // Eight elements of Tanh (isTanh) or Logistic.
    private static void Table256(ref float pi, ref float po, int i, float[] table, bool isTanh)
    {
        Vector256<float> x = Vector256.LoadUnsafe(ref pi, (nuint)i);
        Vector256<float> sign = Vector256.Create(SignBit);
        Vector256<float> one = Vector256.Create(1f);
        Vector256<float> neg = Vector256.LessThan(x, Vector256<float>.Zero);
        Vector256<float> ax = Vector256.ConditionalSelect(neg, Vector256.Xor(x, sign), x);
        Vector256<float> big = Vector256.GreaterThanOrEqual(ax, Vector256.Create(Limit));
        Vector256<float> xs = Vector256.Min(ax * Vector256.Create(Functions.kScaleFactor), Vector256.Create(MaxIndex));
        Vector256<int> idx = Vector256.ConvertToInt32(xs);
        Vector256<float> frac = xs - Vector256.ConvertToSingle(idx);
        ref float t = ref MemoryMarshal.GetArrayDataReference(table);
        int i0 = idx.GetElement(0);
        int i1 = idx.GetElement(1);
        int i2 = idx.GetElement(2);
        int i3 = idx.GetElement(3);
        int i4 = idx.GetElement(4);
        int i5 = idx.GetElement(5);
        int i6 = idx.GetElement(6);
        int i7 = idx.GetElement(7);
        Vector256<float> lo;
        Vector256<float> hi;
        if (Avx.IsSupported)
        {
            // The table values t[i] and t[i + 1] of one element are read as one 64 bit pair (little endian: t[i] is the
            // low half), eight pairs build two registers, and two shuffles split them into the lower and the upper
            // neighbours: fewer loads and inserts than 16 scalar loads. The values are the same.
            ulong p0 = ReadPair(ref t, i0);
            ulong p1 = ReadPair(ref t, i1);
            ulong p2 = ReadPair(ref t, i2);
            ulong p3 = ReadPair(ref t, i3);
            ulong p4 = ReadPair(ref t, i4);
            ulong p5 = ReadPair(ref t, i5);
            ulong p6 = ReadPair(ref t, i6);
            ulong p7 = ReadPair(ref t, i7);
            Vector256<float> a = Vector256.Create(p0, p1, p4, p5).AsSingle();
            Vector256<float> b = Vector256.Create(p2, p3, p6, p7).AsSingle();
            lo = Avx.Shuffle(a, b, 0x88);
            hi = Avx.Shuffle(a, b, 0xDD);
        }
        else
        {
            lo = Vector256.Create(Unsafe.Add(ref t, i0), Unsafe.Add(ref t, i1), Unsafe.Add(ref t, i2), Unsafe.Add(ref t, i3),
                                  Unsafe.Add(ref t, i4), Unsafe.Add(ref t, i5), Unsafe.Add(ref t, i6), Unsafe.Add(ref t, i7));
            hi = Vector256.Create(Unsafe.Add(ref t, i0 + 1), Unsafe.Add(ref t, i1 + 1), Unsafe.Add(ref t, i2 + 1), Unsafe.Add(ref t, i3 + 1),
                                  Unsafe.Add(ref t, i4 + 1), Unsafe.Add(ref t, i5 + 1), Unsafe.Add(ref t, i6 + 1), Unsafe.Add(ref t, i7 + 1));
        }
        Vector256<float> r = lo + (hi - lo) * frac;
        r = Vector256.ConditionalSelect(big, one, r);
        r = Vector256.ConditionalSelect(neg, isTanh ? Vector256.Xor(r, sign) : one - r, r);
        r.StoreUnsafe(ref po, (nuint)i);
    }

    // Two neighbouring table entries t[i] and t[i + 1] as one 64 bit value.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadPair(ref float t, int i)
    {
        return Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref t, i)));
    }

    // Four elements of Tanh (isTanh) or Logistic.
    private static void Table128(ref float pi, ref float po, int i, float[] table, bool isTanh)
    {
        Vector128<float> x = Vector128.LoadUnsafe(ref pi, (nuint)i);
        Vector128<float> sign = Vector128.Create(SignBit);
        Vector128<float> one = Vector128.Create(1f);
        Vector128<float> neg = Vector128.LessThan(x, Vector128<float>.Zero);
        Vector128<float> ax = Vector128.ConditionalSelect(neg, Vector128.Xor(x, sign), x);
        Vector128<float> big = Vector128.GreaterThanOrEqual(ax, Vector128.Create(Limit));
        Vector128<float> xs = Vector128.Min(ax * Vector128.Create(Functions.kScaleFactor), Vector128.Create(MaxIndex));
        Vector128<int> idx = Vector128.ConvertToInt32(xs);
        Vector128<float> frac = xs - Vector128.ConvertToSingle(idx);
        ref float t = ref MemoryMarshal.GetArrayDataReference(table);
        int i0 = idx.GetElement(0);
        int i1 = idx.GetElement(1);
        int i2 = idx.GetElement(2);
        int i3 = idx.GetElement(3);
        Vector128<float> lo = Vector128.Create(Unsafe.Add(ref t, i0), Unsafe.Add(ref t, i1), Unsafe.Add(ref t, i2), Unsafe.Add(ref t, i3));
        Vector128<float> hi = Vector128.Create(Unsafe.Add(ref t, i0 + 1), Unsafe.Add(ref t, i1 + 1), Unsafe.Add(ref t, i2 + 1), Unsafe.Add(ref t, i3 + 1));
        Vector128<float> r = lo + (hi - lo) * frac;
        r = Vector128.ConditionalSelect(big, one, r);
        r = Vector128.ConditionalSelect(neg, isTanh ? Vector128.Xor(r, sign) : one - r, r);
        r.StoreUnsafe(ref po, (nuint)i);
    }

    // functions.h: MultiplyVectorsInPlace: inout[i] *= src[i].
    internal static void MultiplyVectorsInPlace(ReadOnlySpan<float> src, Span<float> inout)
    {
        Debug.Assert(src.Length == inout.Length);
        int n = inout.Length;
        int i = 0;
        ref float ps = ref MemoryMarshal.GetReference(src);
        ref float pd = ref MemoryMarshal.GetReference(inout);
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + 8 <= n; i += 8)
            {
                (Vector256.LoadUnsafe(ref pd, (nuint)i) * Vector256.LoadUnsafe(ref ps, (nuint)i)).StoreUnsafe(ref pd, (nuint)i);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 4 <= n; i += 4)
            {
                (Vector128.LoadUnsafe(ref pd, (nuint)i) * Vector128.LoadUnsafe(ref ps, (nuint)i)).StoreUnsafe(ref pd, (nuint)i);
            }
        }
        for (; i < n; ++i)
        {
            Unsafe.Add(ref pd, i) *= Unsafe.Add(ref ps, i);
        }
    }

    // functions.h: MultiplyAccumulate: output[i] += u[i] * v[i], the product is rounded first.
    internal static void MultiplyAccumulate(ReadOnlySpan<float> u, ReadOnlySpan<float> v, Span<float> output)
    {
        Debug.Assert(u.Length == v.Length);
        Debug.Assert(v.Length == output.Length);
        int n = output.Length;
        int i = 0;
        ref float pu = ref MemoryMarshal.GetReference(u);
        ref float pv = ref MemoryMarshal.GetReference(v);
        ref float po = ref MemoryMarshal.GetReference(output);
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + 8 <= n; i += 8)
            {
                Vector256<float> product = Vector256.LoadUnsafe(ref pu, (nuint)i) * Vector256.LoadUnsafe(ref pv, (nuint)i);
                (Vector256.LoadUnsafe(ref po, (nuint)i) + product).StoreUnsafe(ref po, (nuint)i);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 4 <= n; i += 4)
            {
                Vector128<float> product = Vector128.LoadUnsafe(ref pu, (nuint)i) * Vector128.LoadUnsafe(ref pv, (nuint)i);
                (Vector128.LoadUnsafe(ref po, (nuint)i) + product).StoreUnsafe(ref po, (nuint)i);
            }
        }
        for (; i < n; ++i)
        {
            float product = Unsafe.Add(ref pu, i) * Unsafe.Add(ref pv, i);
            Unsafe.Add(ref po, i) += product;
        }
    }

    // functions.h: ClipVector: vec[i] = ClipToRange(vec[i], lower, upper).
    internal static void ClipVector(Span<float> vec, float lower, float upper)
    {
        int n = vec.Length;
        int i = 0;
        ref float p = ref MemoryMarshal.GetReference(vec);
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> lo = Vector256.Create(lower);
            Vector256<float> hi = Vector256.Create(upper);
            for (; i + 8 <= n; i += 8)
            {
                Vector256<float> x = Vector256.LoadUnsafe(ref p, (nuint)i);
                x = Vector256.ConditionalSelect(Vector256.LessThan(x, lo), lo, x);
                x = Vector256.ConditionalSelect(Vector256.GreaterThan(x, hi), hi, x);
                x.StoreUnsafe(ref p, (nuint)i);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> lo = Vector128.Create(lower);
            Vector128<float> hi = Vector128.Create(upper);
            for (; i + 4 <= n; i += 4)
            {
                Vector128<float> x = Vector128.LoadUnsafe(ref p, (nuint)i);
                x = Vector128.ConditionalSelect(Vector128.LessThan(x, lo), lo, x);
                x = Vector128.ConditionalSelect(Vector128.GreaterThan(x, hi), hi, x);
                x.StoreUnsafe(ref p, (nuint)i);
            }
        }
        for (; i < n; ++i)
        {
            Unsafe.Add(ref p, i) = Helpers.ClipToRange(Unsafe.Add(ref p, i), lower, upper);
        }
    }

    // Four floats to int: the rounding of Helpers.IntCastRounded(float) of a value in [-127, 127]:
    // x >= 0 ? (int)(x + 0.5f) : -(int)(-x + 0.5f).
    private static Vector128<int> RoundToInt(Vector128<float> p)
    {
        Vector128<float> neg = Vector128.LessThan(p, Vector128<float>.Zero);
        Vector128<float> a = Vector128.ConditionalSelect(neg, Vector128.Xor(p, Vector128.Create(SignBit)), p);
        Vector128<int> t = Vector128.ConvertToInt32(a + Vector128.Create(0.5f));
        return Vector128.ConditionalSelect(neg.AsInt32(), Vector128<int>.Zero - t, t);
    }

    // simddetect.cpp: FloatToInt8VectorGeneric:
    // output[i] = (sbyte)IntCastRounded(ClipToRange(input[i] * 127f, -127f, 127f)).
    internal static void FloatToInt8Vector(ReadOnlySpan<float> input, Span<sbyte> output)
    {
        Debug.Assert(input.Length == output.Length);
        int n = output.Length;
        int i = 0;
        ref float pi = ref MemoryMarshal.GetReference(input);
        ref sbyte po = ref MemoryMarshal.GetReference(output);
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> scale = Vector128.Create(127f);
            Vector128<float> lo = Vector128.Create(-127f);
            Vector128<float> hi = Vector128.Create(127f);
            for (; i + 16 <= n; i += 16)
            {
                Vector128<int> r0 = Convert(ref pi, i, scale, lo, hi);
                Vector128<int> r1 = Convert(ref pi, i + 4, scale, lo, hi);
                Vector128<int> r2 = Convert(ref pi, i + 8, scale, lo, hi);
                Vector128<int> r3 = Convert(ref pi, i + 12, scale, lo, hi);
                // The values are in [-127, 127]: the narrowing does not change them.
                Vector128<short> s0 = Vector128.Narrow(r0, r1);
                Vector128<short> s1 = Vector128.Narrow(r2, r3);
                Vector128.Narrow(s0, s1).StoreUnsafe(ref po, (nuint)i);
            }
        }
        for (; i < n; ++i)
        {
            Unsafe.Add(ref po, i) = (sbyte)Helpers.IntCastRounded(Helpers.ClipToRange(Unsafe.Add(ref pi, i) * 127f, -127f, 127f));
        }
    }

    private static Vector128<int> Convert(ref float pi, int i, Vector128<float> scale, Vector128<float> lo, Vector128<float> hi)
    {
        Vector128<float> p = Vector128.LoadUnsafe(ref pi, (nuint)i) * scale;
        p = Vector128.ConditionalSelect(Vector128.LessThan(p, lo), lo, p);
        p = Vector128.ConditionalSelect(Vector128.GreaterThan(p, hi), hi, p);
        return RoundToInt(p);
    }
}
