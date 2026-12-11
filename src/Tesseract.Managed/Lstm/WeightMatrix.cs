// Port of Tesseract 5.5.5 src/lstm/weightmatrix.h and src/lstm/weightmatrix.cpp
// (forward path only, FAST_FLOAT build: TFloat is float).
//
// Ported: TransposedArray (Transpose and WriteStrided(float), the part that the
// forward signatures need), WeightMatrix: DeSerialize (int8 mode and float mode,
// the mode byte with kInt8Flag, kAdamFlag and kDoubleFlag, the scales, the
// narrowing of stored doubles to float), DeSerializeOld (under FAST_FLOAT it
// only reports the error and returns false), InitFloatFromInt, both
// MatrixDotVector overloads, MultiplyAccumulate, RoundInputs, NumOutputs, Dim1,
// Dim2, GetWeights, is_int_mode.
//
// Not ported:
// - Training and conversion code: InitWeightsFloat, RemapOutputs, ConvertToInt,
//   InitBackward, Serialize, VectorDotMatrix, SumOuterTransposed, Update,
//   AddDeltas, CountAlternators, Debug2D, GetDW and the members they use (dw_,
//   updates_ as state, dw_sq_sum_, wf_t_, the adam constants). Recognition
//   models are not trained here. DeSerialize with training = true still reads
//   and drops the updates_ and dw_sq_sum_ arrays, so that the stream position
//   and the accept / reject decision equal upstream; they are not kept.
// - TransposedArray::WriteStrided(double), PrintUnTransposed: training and
//   debugging only.
// - The deserialization of the old (non FAST_FLOAT) float format: upstream
//   rejects it under FAST_FLOAT, and so does this port.
// - IntSimdMatrix::Init and shaped_w_ follow upstream, with the kernels of
//   Arch/IntSimdKernels.cs. The kernel that shaped the weights is remembered, so
//   a later change of the global selection cannot mix layouts. With
//   IntSimdMatrix.intSimdMatrix null the generic path runs. Both give the same bits.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Tesseract.Arch;

using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>Transposed copy of a float matrix (weightmatrix.h TransposedArray).</summary>
internal sealed class TransposedArray : Generic2DArray<float>
{
    // weightmatrix.cpp: TransposedArray::Transpose.
    internal void Transpose(Generic2DArray<float> input)
    {
        int width = input.Dim1;
        int numFeatures = input.Dim2;
        ResizeNoInit(numFeatures, width);
        for (int t = 0; t < width; ++t)
        {
            WriteStrided(t, input[t]);
        }
    }

    // weightmatrix.h: TransposedArray::WriteStrided(int t, const float *data).
    internal void WriteStrided(int t, ReadOnlySpan<float> data)
    {
        int size1 = Dim1;
        for (int i = 0; i < size1; ++i)
        {
            this[i][t] = data[i];
        }
    }
}

/// <summary>Weight matrix of a network layer, float or int8 (weightmatrix.h WeightMatrix).</summary>
internal sealed class WeightMatrix
{
    // weightmatrix.cpp: kInt8Flag.
    private const int kInt8Flag = 1;

    // weightmatrix.cpp: kAdamFlag.
    private const int kAdamFlag = 4;

    // weightmatrix.cpp: kDoubleFlag.
    private const int kDoubleFlag = 128;

    // cstdint: INT8_MAX.
    private const int INT8_MAX = 127;

    // weightmatrix.h: wf_.
    private Generic2DArray<float> wf = new Generic2DArray<float>();

    // weightmatrix.h: wi_.
    private Generic2DArray<sbyte> wi = new Generic2DArray<sbyte>();

    // weightmatrix.h: int_mode_.
    private bool intMode;

    // weightmatrix.h: float_from_int_ and the float copy of the int8 weights (wf_ in upstream). Built at most once and
    // published as a whole with a compare-exchange, so engines that share the matrix never see a half-built copy; the
    // copy is a pure function of wi and scales, so a racing build gives the same bits.
    private Generic2DArray<float>? floatFromIntWeights;

    // weightmatrix.h: use_adam_.
    private bool useAdam;

    // weightmatrix.h: scales_.
    private readonly List<float> scales = new List<float>();

    // weightmatrix.h: shaped_w_ and the kernel it was made for (null: generic path).
    private sbyte[]? shapedW;

    private IntSimdMatrix? shapedFor;

    // The float and int8 kernels of the network this matrix belongs to. Set by DeSerialize (the network passes its
    // KernelSet); a matrix that is not deserialized (the unit tests) takes the set that the static fields describe when
    // it is made. Never written afterwards.
    private KernelSet kernels = KernelSet.Current;

    // weightmatrix.h: WeightMatrix().
    internal WeightMatrix()
    {
        intMode = false;
        useAdam = false;
    }

    // weightmatrix.h: RoundInputs.
    internal int RoundInputs(int size)
    {
        // Every kernel of this port has num_inputs_per_register 1 (see IntSimdMatrix), so there is no rounding.
        return size;
    }

    // weightmatrix.h: is_int_mode.
    internal bool IsIntMode => intMode;

    // weightmatrix.h: NumOutputs.
    internal int NumOutputs => intMode ? wi.Dim1 : wf.Dim1;

    // weightmatrix.h: Dim1.
    internal int Dim1 => intMode ? wi.Dim1 : wf.Dim1;

    // weightmatrix.h: Dim2.
    internal int Dim2 => intMode ? wi.Dim2 : wf.Dim2;

    // weightmatrix.h: GetWeights. Provides one set of weights of the float matrix.
    internal ReadOnlySpan<float> GetWeights(int index)
    {
        return wf[index];
    }

    // Test access: the int8 weights as loaded (wi_), row-major dim1 x dim2.
    internal ReadOnlySpan<sbyte> Int8Weights => wi.Data;

    // Test access: the float weights as loaded (wf_), row-major dim1 x dim2.
    internal ReadOnlySpan<float> FloatWeights => intMode ? FloatFromInt().Data : wf.Data;

    // Test access: scales_ as loaded (including the 1 / INT8_MAX factor).
    internal ReadOnlySpan<float> Scales => CollectionsMarshal.AsSpan(scales);

    // weightmatrix.cpp: FitsFloat (FAST_FLOAT). True if a double read from a model
    // file can be narrowed to float: it is finite and its magnitude does not
    // exceed FLT_MAX. The test works on the bit pattern, as upstream does.
    private static bool FitsFloat(double value)
    {
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value);
        double maxFloat = float.MaxValue;
        ulong maxBits = (ulong)BitConverter.DoubleToInt64Bits(maxFloat);
        return (bits & ~(1UL << 63)) <= maxBits;
    }

    // weightmatrix.cpp: DoubleToFloat (FAST_FLOAT). Returns false if src has an
    // element that does not fit a float.
    private static bool DoubleToFloat(Generic2DArray<double> src, Generic2DArray<float> dst)
    {
        int dim1 = src.Dim1;
        int dim2 = src.Dim2;
        dst.ResizeNoInit(dim1, dim2);
        for (int i = 0; i < dim1; ++i)
        {
            ReadOnlySpan<double> srcI = src[i];
            Span<float> dstI = dst[i];
            for (int j = 0; j < dim2; ++j)
            {
                if (!FitsFloat(srcI[j]))
                {
                    return false;
                }
                dstI[j] = (float)srcI[j];
            }
        }
        return true;
    }

    // weightmatrix.cpp: DeSerialize(TFile *fp, GENERIC_2D_ARRAY<TFloat> &tfloat_array)
    // (FAST_FLOAT: the file holds doubles, which are narrowed to float).
    private static bool DeSerialize(TFile fp, Generic2DArray<float> tfloatArray)
    {
        Generic2DArray<double> doubleArray = new Generic2DArray<double>();
        if (!doubleArray.DeSerialize(fp))
        {
            return false;
        }
        return DoubleToFloat(doubleArray, tfloatArray);
    }

    // weightmatrix.cpp: MatrixDotVectorInternal.
    // Computes matrix.vector v = Wu. u is of size W.dim2() - add_bias_fwd and the
    // output v is of size W.dim1() - skip_bias_back.
    private void MatrixDotVectorInternal(Generic2DArray<float> w, bool addBiasFwd, bool skipBiasBack, ReadOnlySpan<float> u, Span<float> v)
    {
        int numResults = w.Dim1 - (skipBiasBack ? 1 : 0);
        int extent = w.Dim2 - (addBiasFwd ? 1 : 0);
        if (numResults <= 0)
        {
            return;
        }
        kernels.RowDotProducts(w.Data, w.Dim2, numResults, u.Slice(0, extent), v);
        if (addBiasFwd)
        {
            // The bias value of row i is w[i][extent]; the rows are walked on the flat data of the matrix.
            ReadOnlySpan<float> data = w.Data;
            Span<float> results = v.Slice(0, numResults);
            int stride = w.Dim2;
            for (int i = 0; i < results.Length; ++i)
            {
                results[i] += data[i * stride + extent];
            }
        }
    }

    // weightmatrix.cpp: WeightMatrix::DeSerialize. Reads from the given file.
    // Returns false in case of error.
    internal bool DeSerialize(bool training, TFile fp, KernelSet? kernelSet = null)
    {
        kernels = kernelSet ?? KernelSet.Current;
        floatFromIntWeights = null;
        if (!fp.DeSerialize(out byte mode))
        {
            return false;
        }
        intMode = (mode & kInt8Flag) != 0;
        useAdam = (mode & kAdamFlag) != 0;
        if ((mode & kDoubleFlag) == 0)
        {
            return DeSerializeOld(training, fp);
        }
        if (intMode)
        {
            if (!wi.DeSerialize(fp))
            {
                return false;
            }
            // The first dimension is the number of output rows, so it must be at least 1.
            if (wi.Dim1 < 1)
            {
                return false;
            }
            // The second dimension is the number of inputs plus the bias column, so it
            // must be at least 1.
            if (wi.Dim2 < 1)
            {
                return false;
            }
            if (!fp.DeSerialize(out uint size))
            {
                return false;
            }
            // Reject unreasonably large scale vectors.
            if (size > 100000000)
            {
                return false;
            }
            // The scales are stored as doubles, so the file must contain that many bytes.
            if ((ulong)size * sizeof(double) > (ulong)fp.RemainingBytes)
            {
                return false;
            }
            // A valid model carries one scale per output row.
            if ((ulong)size < (ulong)wi.Dim1)
            {
                return false;
            }
            // FAST_FLOAT: the scales are narrowed to float like the weights of a float
            // matrix. As upstream, they are appended to scales_ (empty for a new matrix).
            // The size is bounded by the remaining bytes above.
            scales.Capacity = Math.Max(scales.Capacity, scales.Count + (int)size);
            for (uint n = size; n > 0; n--)
            {
                if (!fp.DeSerialize(out double val) || !FitsFloat(val))
                {
                    return false;
                }
                scales.Add((float)(val / INT8_MAX));
            }
            // IntSimdMatrix::intSimdMatrix->Init (shaped_w_). The scales are not padded:
            // the kernels read only the valid ones.
            shapedW = null;
            shapedFor = kernels.IntKernel;
            if (shapedFor != null)
            {
                shapedW = shapedFor.Init(wi.Data, wi.Dim1, wi.Dim2);
            }
        }
        else
        {
            if (!DeSerialize(fp, wf))
            {
                return false;
            }
            if (training)
            {
                // InitBackward is not ported. The updates_ and dw_sq_sum_ arrays are
                // read and dropped, to consume the stream as upstream does.
                Generic2DArray<float> updates = new Generic2DArray<float>();
                if (!DeSerialize(fp, updates))
                {
                    return false;
                }
                if (useAdam)
                {
                    Generic2DArray<float> dwSqSum = new Generic2DArray<float>();
                    if (!DeSerialize(fp, dwSqSum))
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    // weightmatrix.cpp: WeightMatrix::DeSerializeOld (FAST_FLOAT branch). The old
    // (float) format is not supported: the model fails to load.
    internal bool DeSerializeOld(bool training, TFile fp)
    {
        TessLog.TPrintf("Error: old format weight matrix not supported, cannot load model\n");
        return false;
    }

    // weightmatrix.cpp: WeightMatrix::MatrixDotVector(const TFloat *u, TFloat *v).
    // Computes matrix.vector v = Wu. u is of size W.dim2() - 1 and the output v is of
    // size W.dim1(). u is imagined to have an extra element at the end with value 1, to
    // implement the bias, but it doesn't actually have it. In int mode this needs the
    // float copy of the weights, see InitFloatFromInt.
    internal void MatrixDotVector(ReadOnlySpan<float> u, Span<float> v)
    {
        MatrixDotVectorInternal(intMode ? FloatFromInt() : wf, true, false, u, v);
    }

    // weightmatrix.cpp: WeightMatrix::InitFloatFromInt. Makes a float copy of the int
    // weights, so that MatrixDotVector can also be used with a float input. The result
    // is the same as for an int8 input of INT8_MAX * u. Does nothing if the copy exists
    // or if not in int mode.
    internal void InitFloatFromInt()
    {
        if (intMode)
        {
            FloatFromInt();
        }
    }

    // The float copy of the int8 weights; built on first use.
    private Generic2DArray<float> FloatFromInt()
    {
        Generic2DArray<float>? existing = Volatile.Read(ref floatFromIntWeights);
        if (existing != null)
        {
            return existing;
        }
        int dim1 = wi.Dim1;
        int dim2 = wi.Dim2;
        Generic2DArray<float> copy = new Generic2DArray<float>();
        copy.ResizeNoInit(dim1, dim2);
        for (int i = 0; i < dim1; ++i)
        {
            ReadOnlySpan<sbyte> iLine = wi[i];
            Span<float> fLine = copy[i];
            // scales_ includes a factor 1 / INT8_MAX for the int8 input.
            float scale = scales[i] * INT8_MAX;
            for (int j = 0; j < dim2; ++j)
            {
                fLine[j] = iLine[j] * scale;
            }
        }
        return Interlocked.CompareExchange(ref floatFromIntWeights, copy, null) ?? copy;
    }

    // weightmatrix.cpp: WeightMatrix::MatrixDotVector(const int8_t *u, TFloat *v).
    // u has Dim2 - 1 elements and v has Dim1 elements.
    internal void MatrixDotVector(ReadOnlySpan<sbyte> u, Span<float> v)
    {
        Debug.Assert(intMode);
        if (shapedFor != null && shapedW != null)
        {
            shapedFor.matrixDotVectorFunction!(wi.Dim1, wi.Dim2, shapedW, CollectionsMarshal.AsSpan(scales), u.Slice(0, wi.Dim2 - 1), v.Slice(0, wi.Dim1));
            return;
        }
        IntSimdMatrix.MatrixDotVector(wi.Data, CollectionsMarshal.AsSpan(scales), u.Slice(0, wi.Dim2 - 1), v.Slice(0, wi.Dim1));
    }

    // weightmatrix.cpp: WeightMatrix::MultiplyAccumulate. MatrixDotVector for peep
    // weights: adds the component-wise products of *this[0] and v to inout.
    internal void MultiplyAccumulate(ReadOnlySpan<float> v, Span<float> inout)
    {
        Debug.Assert(!intMode);
        Debug.Assert(wf.Dim1 == 1);
        int n = wf.Dim2;
        ReadOnlySpan<float> u = wf[0];
        for (int i = 0; i < n; ++i)
        {
            inout[i] += u[i] * v[i];
        }
    }
}
