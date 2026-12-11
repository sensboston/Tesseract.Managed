// Port of Tesseract 5.5.5 src/lstm/stridemap.h and stridemap.cpp.
// All methods are used by forward indexing. SetStride deliberately appends, as upstream does.
using System;
using System.Collections.Generic;

namespace Tesseract.Lstm;

internal enum FlexDimensions
{
    FD_BATCH,
    FD_HEIGHT,
    FD_WIDTH,
    FD_DIMSIZE,
}

internal sealed class StrideMap
{
    private readonly int[] shape_ = new int[3];
    private readonly int[] t_increments_ = new int[3];
    private readonly List<int> heights_ = new();
    private readonly List<int> widths_ = new();

    // stridemap.h: StrideMap::StrideMap.
    internal StrideMap()
    {
    }

    // stridemap.h: assignment from a default StrideMap without allocating a temporary.
    internal void Reset()
    {
        Array.Clear(shape_);
        Array.Clear(t_increments_);
        heights_.Clear();
        widths_.Clear();
    }

    // stridemap.h: StrideMap copy constructor.
    internal StrideMap(StrideMap src)
    {
        CopyFrom(src);
    }

    // stridemap.h: StrideMap::operator=.
    internal void CopyFrom(StrideMap src)
    {
        if (ReferenceEquals(this, src))
        {
            return;
        }
        src.shape_.CopyTo(shape_, 0);
        src.t_increments_.CopyTo(t_increments_, 0);
        heights_.Clear();
        widths_.Clear();
        heights_.AddRange(src.heights_);
        widths_.AddRange(src.widths_);
    }

    // stridemap.cpp: StrideMap::SetStride.
    internal void SetStride(ReadOnlySpan<(int height, int width)> h_w_pairs)
    {
        int max_height = 0;
        int max_width = 0;
        foreach (var hw in h_w_pairs)
        {
            heights_.Add(hw.height);
            widths_.Add(hw.width);
            max_height = Math.Max(max_height, hw.height);
            max_width = Math.Max(max_width, hw.width);
        }
        shape_[0] = heights_.Count;
        shape_[1] = max_height;
        shape_[2] = max_width;
        ComputeTIncrements();
    }

    // stridemap.cpp: StrideMap::ScaleXY.
    internal void ScaleXY(int x_factor, int y_factor)
    {
        for (int i = 0; i < heights_.Count; ++i)
        {
            heights_[i] /= y_factor;
            widths_[i] /= x_factor;
        }
        shape_[1] /= y_factor;
        shape_[2] /= x_factor;
        ComputeTIncrements();
    }

    // stridemap.cpp: StrideMap::ReduceWidthTo1.
    internal void ReduceWidthTo1()
    {
        for (int i = 0; i < widths_.Count; ++i)
        {
            widths_[i] = 1;
        }
        shape_[2] = 1;
        ComputeTIncrements();
    }

    // stridemap.cpp: StrideMap::TransposeXY.
    internal void TransposeXY()
    {
        (shape_[1], shape_[2]) = (shape_[2], shape_[1]);
        for (int i = 0; i < heights_.Count; ++i)
        {
            (heights_[i], widths_[i]) = (widths_[i], heights_[i]);
        }
        ComputeTIncrements();
    }

    // stridemap.h: StrideMap::Size.
    internal int Size(FlexDimensions dimension) => shape_[(int)dimension];

    // stridemap.h: StrideMap::Width.
    internal int Width() => t_increments_[0] * shape_[0];

    // stridemap.h: t_increments_[dimension], the step of the time index per step in one dimension.
    internal int TIncrement(FlexDimensions dimension) => t_increments_[(int)dimension];

    // stridemap.cpp: StrideMap::ComputeTIncrements.
    private void ComputeTIncrements()
    {
        t_increments_[2] = 1;
        t_increments_[1] = shape_[2];
        t_increments_[0] = shape_[2] * shape_[1];
    }

    internal struct Index
    {
        private readonly StrideMap stride_map_;
        private int batch_;
        private int y_;
        private int x_;
        internal int t { get; private set; }

        // stridemap.h: StrideMap::Index::Index.
        internal Index(StrideMap stride_map, int batch = 0, int y = 0, int x = 0)
        {
            stride_map_ = stride_map;
            batch_ = batch;
            y_ = y;
            x_ = x;
            t = 0;
            SetTFromIndices();
        }

        // stridemap.h: StrideMap::Index::index.
        internal readonly int index(FlexDimensions dimension) => dimension switch
        {
            FlexDimensions.FD_BATCH => batch_,
            FlexDimensions.FD_HEIGHT => y_,
            _ => x_,
        };

        // stridemap.h: StrideMap::Index::InitToFirst.
        internal void InitToFirst()
        {
            batch_ = 0;
            y_ = 0;
            x_ = 0;
            t = 0;
        }

        // stridemap.h: StrideMap::Index::InitToLast.
        internal void InitToLast()
        {
            InitToLastOfBatch(MaxIndexOfDim(FlexDimensions.FD_BATCH));
        }

        // stridemap.cpp: StrideMap::Index::IsValid.
        internal readonly bool IsValid()
        {
            if (batch_ < 0 || y_ < 0 || x_ < 0)
            {
                return false;
            }
            return batch_ <= MaxIndexOfDim(FlexDimensions.FD_BATCH) &&
                y_ <= MaxIndexOfDim(FlexDimensions.FD_HEIGHT) &&
                x_ <= MaxIndexOfDim(FlexDimensions.FD_WIDTH);
        }

        // stridemap.cpp: StrideMap::Index::IsLast.
        internal readonly bool IsLast(FlexDimensions dimension) => MaxIndexOfDim(dimension) == index(dimension);

        // stridemap.cpp: StrideMap::Index::MaxIndexOfDim.
        internal readonly int MaxIndexOfDim(FlexDimensions dim)
        {
            int max_index = stride_map_.shape_[(int)dim] - 1;
            if (dim == FlexDimensions.FD_BATCH)
            {
                return max_index;
            }
            var sizes = dim == FlexDimensions.FD_HEIGHT ? stride_map_.heights_ : stride_map_.widths_;
            if (batch_ >= sizes.Count || sizes[batch_] > max_index)
            {
                return max_index;
            }
            return sizes[batch_] - 1;
        }

        // stridemap.cpp: StrideMap::Index::AddOffset.
        internal bool AddOffset(int offset, FlexDimensions dimension)
        {
            SetIndex(dimension, index(dimension) + offset);
            SetTFromIndices();
            return IsValid();
        }

        // stridemap.cpp: StrideMap::Index::Increment.
        internal bool Increment()
        {
            for (int d = 2; d >= 0; --d)
            {
                var dim = (FlexDimensions)d;
                if (!IsLast(dim))
                {
                    t += stride_map_.t_increments_[d];
                    SetIndex(dim, index(dim) + 1);
                    return true;
                }
                t -= stride_map_.t_increments_[d] * index(dim);
                SetIndex(dim, 0);
            }
            return false;
        }

        // stridemap.cpp: StrideMap::Index::Decrement.
        internal bool Decrement()
        {
            for (int d = 2; d >= 0; --d)
            {
                var dim = (FlexDimensions)d;
                if (index(dim) > 0)
                {
                    SetIndex(dim, index(dim) - 1);
                    if (d == 0)
                    {
                        InitToLastOfBatch(batch_);
                    }
                    else
                    {
                        t -= stride_map_.t_increments_[d];
                    }
                    return true;
                }
                SetIndex(dim, MaxIndexOfDim(dim));
                t += stride_map_.t_increments_[d] * index(dim);
            }
            return false;
        }

        // stridemap.cpp: StrideMap::Index::InitToLastOfBatch.
        private void InitToLastOfBatch(int batch)
        {
            batch_ = batch;
            y_ = MaxIndexOfDim(FlexDimensions.FD_HEIGHT);
            x_ = MaxIndexOfDim(FlexDimensions.FD_WIDTH);
            SetTFromIndices();
        }

        // stridemap.cpp: StrideMap::Index::SetTFromIndices.
        private void SetTFromIndices()
        {
            t = batch_ * stride_map_.t_increments_[0] + y_ * stride_map_.t_increments_[1] + x_;
        }

        // stridemap.h: indices_ access, stored inline to make Index a value type.
        private void SetIndex(FlexDimensions dim, int value)
        {
            switch (dim)
            {
                case FlexDimensions.FD_BATCH:
                    batch_ = value;
                    break;
                case FlexDimensions.FD_HEIGHT:
                    y_ = value;
                    break;
                default:
                    x_ = value;
                    break;
            }
        }
    }
}
