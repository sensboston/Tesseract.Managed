// Port of Tesseract 5.5.5 src/lstm/networkio.h and networkio.cpp.
// Not ported: Backward, AnySuspiciousTruth, ComputeCombinerDeltas and derivative
// FuncMultiply variants (training); ToPix and Print (debug visualization).
// CopyAll and AddAllToFloat retain the upstream float-only behavior.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Tesseract.Arch;
using Tesseract.CCUtil;
using static Tesseract.Lstm.FlexDimensions;

namespace Tesseract.Lstm;

internal sealed partial class NetworkIO
{
    private readonly Generic2DArray<float> f_ = new();
    private readonly Generic2DArray<sbyte> i_ = new();
    internal bool int_mode;
    internal StrideMap stride_map { get; } = new();
    internal Generic2DArray<float> float_array => f_;
    internal Generic2DArray<sbyte> int_array => i_;

    // networkio.h: NetworkIO::NetworkIO.
    public NetworkIO()
    {
    }

    // networkio.h: NetworkIO::Width.
    internal int Width() => int_mode ? i_.Dim1 : f_.Dim1;

    // networkio.h: NetworkIO::NumFeatures.
    internal int NumFeatures() => int_mode ? i_.Dim2 : f_.Dim2;

    // networkio.h: NetworkIO::f.
    internal Span<float> f(int t)
    {
        Require(!int_mode);
        return f_[t];
    }

    // networkio.h: NetworkIO::i.
    internal ReadOnlySpan<sbyte> i(int t)
    {
        Require(int_mode);
        return i_[t];
    }

    // networkio.h: NetworkIO::Resize.
    internal void Resize(NetworkIO src, int num_features)
    {
        ResizeToMap(src.int_mode, src.stride_map, num_features);
    }

    // networkio.h: NetworkIO::ResizeFloat.
    internal void ResizeFloat(NetworkIO src, int num_features)
    {
        ResizeToMap(false, src.stride_map, num_features);
    }

    // networkio.cpp: NetworkIO::Resize2d.
    internal void Resize2d(bool int_mode, int width, int num_features)
    {
        stride_map.Reset();
        ResizeStorage(int_mode, width, num_features);
    }

    // networkio.cpp: NetworkIO::ResizeToMap.
    internal void ResizeToMap(bool int_mode, StrideMap map, int num_features)
    {
        stride_map.CopyFrom(map);
        ResizeStorage(int_mode, map.Width(), num_features);
        ZeroInvalidElements();
    }

    // networkio.cpp: Resize2d/ResizeToMap storage resizing, factored without row objects.
    private void ResizeStorage(bool mode, int width, int num_features)
    {
        int_mode = mode;
        if (mode)
        {
            i_.ResizeNoInit(width, num_features, GetPadding(num_features));
        }
        else
        {
            f_.ResizeNoInit(width, num_features);
        }
    }

    // networkio.cpp: NetworkIO::ResizeScaled.
    internal void ResizeScaled(NetworkIO src, int x_scale, int y_scale, int num_features)
    {
        stride_map.CopyFrom(src.stride_map);
        stride_map.ScaleXY(x_scale, y_scale);
        ResizeToMap(src.int_mode, stride_map, num_features);
    }

    // networkio.cpp: NetworkIO::ResizeXTo1.
    internal void ResizeXTo1(NetworkIO src, int num_features)
    {
        stride_map.CopyFrom(src.stride_map);
        stride_map.ReduceWidthTo1();
        ResizeToMap(src.int_mode, stride_map, num_features);
    }

    // networkio.cpp: NetworkIO::Zero.
    internal void Zero()
    {
        if (int_mode)
        {
            i_.Data.Clear();
        }
        else
        {
            f_.Data.Clear();
        }
    }

    // networkio.h: NetworkIO::ZeroTimeStep.
    internal void ZeroTimeStep(int t)
    {
        if (int_mode)
        {
            i_[t].Clear();
        }
        else
        {
            f_[t].Clear();
        }
    }

    // networkio.cpp: NetworkIO::ZeroInvalidElements. Walk the same padding in packed order.
    internal void ZeroInvalidElements()
    {
        int full_width = stride_map.Size(FD_WIDTH);
        int full_height = stride_map.Size(FD_HEIGHT);
        for (int b = 0; b < stride_map.Size(FD_BATCH); ++b)
        {
            var index = new StrideMap.Index(stride_map, b);
            int end_x = index.MaxIndexOfDim(FD_WIDTH) + 1;
            int end_y = index.MaxIndexOfDim(FD_HEIGHT) + 1;
            for (int y = 0; y < full_height; ++y)
            {
                for (int x = y < end_y ? end_x : 0; x < full_width; ++x)
                {
                    ZeroTimeStep((b * full_height + y) * full_width + x);
                }
            }
        }
    }

    // networkio.cpp: NetworkIO::CopyTimeStepFrom.
    internal void CopyTimeStepFrom(int dest_t, NetworkIO src, int src_t)
    {
        CopyTimeStepGeneral(dest_t, 0, NumFeatures(), src, src_t, 0);
    }

    // networkio.cpp: NetworkIO::CopyTimeStepGeneral.
    internal void CopyTimeStepGeneral(int dest_t, int dest_offset, int num_features, NetworkIO src, int src_t, int src_offset)
    {
        Require(int_mode == src.int_mode);
        if (int_mode)
        {
            src.i_[src_t].Slice(src_offset, num_features).CopyTo(i_[dest_t].Slice(dest_offset, num_features));
        }
        else
        {
            src.f_[src_t].Slice(src_offset, num_features).CopyTo(f_[dest_t].Slice(dest_offset, num_features));
        }
    }

    // networkio.cpp: NetworkIO::Randomize.
    internal void Randomize(int t, int offset, int num_features, TRand randomizer)
    {
        if (int_mode)
        {
            Span<sbyte> row = i_[t].Slice(offset, num_features);
            for (int j = 0; j < row.Length; ++j)
            {
                row[j] = (sbyte)Helpers.IntCastRounded(randomizer.SignedRand(127));
            }
        }
        else
        {
            Span<float> row = f_[t].Slice(offset, num_features);
            for (int j = 0; j < row.Length; ++j)
            {
                row[j] = (float)randomizer.SignedRand(1.0);
            }
        }
    }

    // networkio.cpp: NetworkIO::ReadTimeStep.
    internal void ReadTimeStep(int t, Span<float> output)
    {
        if (!int_mode)
        {
            f_[t].CopyTo(output);
            return;
        }
        for (int j = 0; j < NumFeatures(); ++j)
        {
            output[j] = i_[t][j] / 127f;
        }
    }

    // networkio.cpp: NetworkIO::AddTimeStep.
    internal void AddTimeStep(int t, Span<float> inout)
    {
        AddTimeStepPart(t, 0, NumFeatures(), inout);
    }

    // networkio.cpp: NetworkIO::AddTimeStepPart.
    internal void AddTimeStepPart(int t, int offset, int num_features, Span<float> inout)
    {
        for (int j = 0; j < num_features; ++j)
        {
            inout[j] += int_mode ? i_[t][offset + j] / 127f : f_[t][offset + j];
        }
    }

    // networkio.cpp: NetworkIO::WriteTimeStep.
    internal void WriteTimeStep(int t, ReadOnlySpan<float> input)
    {
        WriteTimeStepPart(t, 0, NumFeatures(), input);
    }

    // networkio.cpp: NetworkIO::WriteTimeStepPart.
    internal void WriteTimeStepPart(int t, int offset, int num_features, ReadOnlySpan<float> input)
    {
        if (int_mode)
        {
            FunctionsSimd.FloatToInt8Vector(input.Slice(0, num_features), i_[t].Slice(offset, num_features));
        }
        else
        {
            input.Slice(0, num_features).CopyTo(f_[t].Slice(offset, num_features));
        }
    }

    // networkio.cpp: NetworkIO::MaxpoolTimeStep.
    internal void MaxpoolTimeStep(int dest_t, NetworkIO src, int src_t, Span<int> max_line)
    {
        Require(int_mode == src.int_mode);
        int n = NumFeatures();
        if (int_mode)
        {
            Span<sbyte> dest = i_[dest_t].Slice(0, n);
            ReadOnlySpan<sbyte> from = src.i_[src_t].Slice(0, n);
            if (max_line.Length == 0)
            {
                MaxInto(dest, from);
                return;
            }
            for (int j = 0; j < dest.Length; ++j)
            {
                if (dest[j] < from[j])
                {
                    dest[j] = from[j];
                    max_line[j] = src_t;
                }
            }
        }
        else
        {
            Span<float> dest = f_[dest_t].Slice(0, n);
            ReadOnlySpan<float> from = src.f_[src_t].Slice(0, n);
            if (max_line.Length == 0)
            {
                MaxInto(dest, from);
                return;
            }
            for (int j = 0; j < dest.Length; ++j)
            {
                if (dest[j] < from[j])
                {
                    dest[j] = from[j];
                    max_line[j] = src_t;
                }
            }
        }
    }

    // The loop of MaxpoolTimeStep without max_line, for float: if (dest[j] < from[j]) dest[j] = from[j]. The vector
    // code selects on the same ordered comparison, so every lane gets the same value as the scalar loop, including
    // negative zero (equal values keep dest) and NaN (never replaces).
    private static void MaxInto(Span<float> dest, ReadOnlySpan<float> from)
    {
        int n = dest.Length;
        int j = 0;
        ref float pd = ref MemoryMarshal.GetReference(dest);
        ref float ps = ref MemoryMarshal.GetReference(from);
        if (Vector256.IsHardwareAccelerated)
        {
            for (; j + 8 <= n; j += 8)
            {
                Vector256<float> d = Vector256.LoadUnsafe(ref pd, (nuint)j);
                Vector256<float> s = Vector256.LoadUnsafe(ref ps, (nuint)j);
                Vector256.ConditionalSelect(Vector256.LessThan(d, s), s, d).StoreUnsafe(ref pd, (nuint)j);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; j + 4 <= n; j += 4)
            {
                Vector128<float> d = Vector128.LoadUnsafe(ref pd, (nuint)j);
                Vector128<float> s = Vector128.LoadUnsafe(ref ps, (nuint)j);
                Vector128.ConditionalSelect(Vector128.LessThan(d, s), s, d).StoreUnsafe(ref pd, (nuint)j);
            }
        }
        for (; j < n; ++j)
        {
            if (Unsafe.Add(ref pd, j) < Unsafe.Add(ref ps, j))
            {
                Unsafe.Add(ref pd, j) = Unsafe.Add(ref ps, j);
            }
        }
    }

    // The same for int8.
    private static void MaxInto(Span<sbyte> dest, ReadOnlySpan<sbyte> from)
    {
        int n = dest.Length;
        int j = 0;
        ref sbyte pd = ref MemoryMarshal.GetReference(dest);
        ref sbyte ps = ref MemoryMarshal.GetReference(from);
        if (Vector256.IsHardwareAccelerated)
        {
            for (; j + 32 <= n; j += 32)
            {
                Vector256.Max(Vector256.LoadUnsafe(ref pd, (nuint)j), Vector256.LoadUnsafe(ref ps, (nuint)j)).StoreUnsafe(ref pd, (nuint)j);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; j + 16 <= n; j += 16)
            {
                Vector128.Max(Vector128.LoadUnsafe(ref pd, (nuint)j), Vector128.LoadUnsafe(ref ps, (nuint)j)).StoreUnsafe(ref pd, (nuint)j);
            }
        }
        for (; j < n; ++j)
        {
            if (Unsafe.Add(ref pd, j) < Unsafe.Add(ref ps, j))
            {
                Unsafe.Add(ref pd, j) = Unsafe.Add(ref ps, j);
            }
        }
    }

    // networkio.cpp: NetworkIO::MinOfMaxes.
    internal float MinOfMaxes()
    {
        float min_max = 0f;
        for (int t = 0; t < Width(); ++t)
        {
            float max_value = -float.MaxValue;
            for (int j = 0; j < NumFeatures(); ++j)
            {
                float value = int_mode ? i_[t][j] : f_[t][j];
                if (value > max_value)
                {
                    max_value = value;
                }
            }
            if (t == 0 || max_value < min_max)
            {
                min_max = max_value;
            }
        }
        return min_max;
    }

    // networkio.h: NetworkIO::Max / matrix.h: GENERIC_2D_ARRAY::Max.
    internal float Max()
    {
        if (Width() == 0 || NumFeatures() == 0)
        {
            return 0f;
        }
        float result = int_mode ? i_[0][0] : f_[0][0];
        for (int t = 0; t < Width(); ++t)
        {
            for (int j = 0; j < NumFeatures(); ++j)
            {
                float value = int_mode ? i_[t][j] : f_[t][j];
                if (value > result)
                {
                    result = value;
                }
            }
        }
        return result;
    }

    // networkio.cpp: NetworkIO::CombineOutputs.
    internal void CombineOutputs(NetworkIO base_output, NetworkIO combiner_output)
    {
        int no = base_output.NumFeatures();
        Require(combiner_output.NumFeatures() == no + 1);
        Resize(base_output, no);
        for (int t = 0; t < Width(); ++t)
        {
            float base_weight = int_mode ? combiner_output.i_[t][no] / 127f : combiner_output.f_[t][no];
            float boost_weight = 1f - base_weight;
            for (int j = 0; j < no; ++j)
            {
                if (int_mode)
                {
                    i_[t][j] = (sbyte)Helpers.IntCastRounded(base_output.i_[t][j] * base_weight + combiner_output.i_[t][j] * boost_weight);
                }
                else
                {
                    f_[t][j] = base_output.f_[t][j] * base_weight + combiner_output.f_[t][j] * boost_weight;
                }
            }
        }
    }

    // networkio.h: NetworkIO::operator=(NetworkIO&&) and the implicit copy assignment. Makes
    // this object equal to src in every member (int_mode_, f_, i_ and stride_map_).
    internal void Assign(NetworkIO src)
    {
        int_mode = src.int_mode;
        stride_map.CopyFrom(src.stride_map);
        f_.CopyFrom(src.f_);
        i_.CopyFrom(src.i_);
    }

    // networkio.cpp: NetworkIO::CopyAll. Upstream copies only f_, even in int mode.
    internal void CopyAll(NetworkIO src)
    {
        Require(int_mode == src.int_mode);
        f_.CopyFrom(src.f_);
    }

    // networkio.cpp: NetworkIO::AddAllToFloat.
    internal void AddAllToFloat(NetworkIO src)
    {
        Require(!int_mode && !src.int_mode);
        for (int j = 0; j < f_.Data.Length; ++j)
        {
            f_.Data[j] += src.f_.Data[j];
        }
    }

    // networkio.cpp: NetworkIO::SubtractAllFromFloat.
    internal void SubtractAllFromFloat(NetworkIO src)
    {
        Require(!int_mode && !src.int_mode);
        for (int j = 0; j < f_.Data.Length; ++j)
        {
            f_.Data[j] -= src.f_.Data[j];
        }
    }

    // networkio.cpp: NetworkIO::CopyWithNormalization.
    internal void CopyWithNormalization(NetworkIO src, NetworkIO scale)
    {
        Require(!int_mode && !src.int_mode && !scale.int_mode);
        float src_max = MaxAbs(src.f_.Data);
        float scale_max = MaxAbs(scale.f_.Data);
        Require(float.IsFinite(src_max) && float.IsFinite(scale_max));
        if (src_max > 0f)
        {
            float factor = scale_max / src_max;
            for (int t = 0; t < src.Width(); ++t)
            {
                for (int j = 0; j < src.NumFeatures(); ++j)
                {
                    f_[t][j] = src.f_[t][j] * factor;
                }
            }
        }
        else
        {
            f_.Clear();
        }
    }

    // matrix.h: GENERIC_2D_ARRAY::MaxAbs.
    private static float MaxAbs(ReadOnlySpan<float> values)
    {
        float result = 0f;
        foreach (float value in values)
        {
            if (MathF.Abs(value) > result)
            {
                result = MathF.Abs(value);
            }
        }
        return result;
    }

    // networkio.h: NetworkIO::ScaleFloatBy.
    internal void ScaleFloatBy(float factor)
    {
        for (int j = 0; j < f_.Data.Length; ++j)
        {
            f_.Data[j] *= factor;
        }
    }

    // networkio.cpp: NetworkIO::CopyWithYReversal.
    internal void CopyWithYReversal(NetworkIO src)
    {
        CopyReordered(src, 1);
    }

    // networkio.cpp: NetworkIO::CopyWithXReversal.
    internal void CopyWithXReversal(NetworkIO src)
    {
        CopyReordered(src, 2);
    }

    // networkio.cpp: NetworkIO::CopyWithXYTranspose.
    internal void CopyWithXYTranspose(NetworkIO src)
    {
        CopyReordered(src, 3);
    }

    // networkio.cpp: CopyWithYReversal/CopyWithXReversal/CopyWithXYTranspose index mapping.
    private void CopyReordered(NetworkIO src, int operation)
    {
        stride_map.CopyFrom(src.stride_map);
        if (operation == 3)
        {
            stride_map.TransposeXY();
        }
        ResizeToMap(src.int_mode, stride_map, src.NumFeatures());
        var index = new StrideMap.Index(src.stride_map);
        do
        {
            int y = index.index(FD_HEIGHT);
            int x = index.index(FD_WIDTH);
            if (operation == 1)
            {
                y = index.MaxIndexOfDim(FD_HEIGHT) - y;
            }
            else if (operation == 2)
            {
                x = index.MaxIndexOfDim(FD_WIDTH) - x;
            }
            else
            {
                (y, x) = (x, y);
            }
            var dest_index = new StrideMap.Index(stride_map, index.index(FD_BATCH), y, x);
            CopyTimeStepFrom(dest_index.t, src, index.t);
        } while (index.Increment());
    }

    // networkio.cpp: NetworkIO::CopyPacking. Preserve upstream's tail-zero offset of zero.
    internal int CopyPacking(NetworkIO src, int feature_offset)
    {
        Require(int_mode == src.int_mode);
        int num_features = src.NumFeatures();
        for (int t = 0; t < src.Width(); ++t)
        {
            CopyTimeStepGeneral(t, feature_offset, num_features, src, t, 0);
        }
        for (int t = src.Width(); t < Width(); ++t)
        {
            if (int_mode)
            {
                i_[t].Slice(0, num_features).Clear();
            }
            else
            {
                f_[t].Slice(0, num_features).Clear();
            }
        }
        return num_features + feature_offset;
    }

    // networkio.cpp: NetworkIO::CopyUnpacking.
    internal void CopyUnpacking(NetworkIO src, int feature_offset, int num_features)
    {
        Resize(src, num_features);
        for (int t = 0; t < src.Width(); ++t)
        {
            CopyTimeStepGeneral(t, 0, num_features, src, t, feature_offset);
        }
    }

    // networkio.cpp: NetworkIO::Transpose (TransposedArray is contiguous GENERIC_2D_ARRAY).
    internal void Transpose(Generic2DArray<float> dest)
    {
        dest.ResizeNoInit(NumFeatures(), Width());
        for (int t = 0; t < Width(); ++t)
        {
            for (int j = 0; j < NumFeatures(); ++j)
            {
                dest[j][t] = f_[t][j];
            }
        }
    }

    // networkio.cpp: NetworkIO::ClipVector.
    internal void ClipVector(int t, float range)
    {
        Require(!int_mode);
        for (int j = 0; j < NumFeatures(); ++j)
        {
            f_[t][j] = Helpers.ClipToRange(f_[t][j], -range, range);
        }
    }

    // networkio.h: NetworkIO::FuncMultiply. Caller supplies a reusable, non-capturing function.
    internal void FuncMultiply(NetworkIO v_io, int t, Span<float> product, Func<float, float> func)
    {
        Require(!int_mode && !v_io.int_mode);
        for (int j = 0; j < NumFeatures(); ++j)
        {
            product[j] = func(f_[t][j]) * v_io.f_[t][j];
        }
    }

    // networkio.cpp: NetworkIO::GetPadding. Every int8 kernel of this port handles the tail of the inputs itself
    // (num_inputs_per_register is 1, see IntSimdMatrix), so the padding is always 0 and does not depend on the kernel.
    private static int GetPadding(int num_features)
    {
        return 0;
    }

    // errcode.h: ASSERT_HOST in networkio.h/networkio.cpp.
    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("NetworkIO assertion failed.");
        }
    }
}
