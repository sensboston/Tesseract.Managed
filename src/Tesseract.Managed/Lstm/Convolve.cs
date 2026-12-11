// Port of Tesseract 5.5.5 src/lstm/convolve.h and src/lstm/convolve.cpp.
//
// Ported: the constructor, spec, DeSerialize (with the parameter and overflow checks), Forward.
//
// Not ported:
// - Serialize, Backward.
using System;
using Tesseract.CCUtil;
using static Tesseract.Lstm.FlexDimensions;

namespace Tesseract.Lstm;

/// <summary>convolve.h: Convolve. Makes each time-step deeper by copying the inputs of a window around it.</summary>
internal sealed class Convolve : Network
{
    // convolve.h: half_x_. Serialized data: the half-size of the window in x.
    private int half_x_;

    // convolve.h: half_y_. Serialized data: the half-size of the window in y.
    private int half_y_;

    // convolve.cpp: Convolve::Convolve. The area of convolution is 2*half_x + 1 by
    // 2*half_y + 1, forcing it to always be odd, so the center is the current pixel.
    internal Convolve(string name, int ni, int half_x, int half_y)
        : base(NetworkType.NT_CONVOLVE, name, ni, ni * (2 * half_x + 1) * (2 * half_y + 1))
    {
        half_x_ = half_x;
        half_y_ = half_y;
    }

    // convolve.h: spec().
    internal override string Spec()
    {
        return "C" + I(half_y_ * 2 + 1) + "," + I(half_x_ * 2 + 1);
    }

    // convolve.h: half_x_ and half_y_, read access for the tests.
    internal int HalfX => half_x_;
    internal int HalfY => half_y_;

    // convolve.cpp: Convolve::DeSerialize. Reads from the given file. Returns false in
    // case of error.
    internal override bool DeSerialize(TFile fp)
    {
        if (!fp.DeSerialize(out half_x_))
        {
            return false;
        }
        if (!fp.DeSerialize(out half_y_))
        {
            return false;
        }
        if (half_x_ < 0 || half_y_ < 0 || ni_ <= 0)
        {
            TessLog.TPrintf("Error: invalid Convolve parameters: ni=" + I(ni_) + " half_x=" + I(half_x_) +
                            " half_y=" + I(half_y_) + "\n");
            return false;
        }
        long kx = 2L * half_x_ + 1;
        long ky = 2L * half_y_ + 1;
        // Stepwise overflow check: ni_ * kx * ky must fit in int.
        if (kx > int.MaxValue / ky)
        {
            TessLog.TPrintf("Error: Convolve output-channel count overflows: ni=" + I(ni_) + " half_x=" + I(half_x_) +
                            " half_y=" + I(half_y_) + "\n");
            return false;
        }
        long kxky = kx * ky;
        if (ni_ > int.MaxValue / kxky)
        {
            TessLog.TPrintf("Error: Convolve output-channel count overflows: ni=" + I(ni_) + " half_x=" + I(half_x_) +
                            " half_y=" + I(half_y_) + "\n");
            return false;
        }
        no_ = (int)(ni_ * kxky);
        return true;
    }

    // convolve.cpp: Convolve::Forward. Runs forward propagation of activations on the
    // input line. See Network for a detailed discussion of the arguments.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        output.Resize(input, no_);
        if (output.int_mode != input.int_mode)
        {
            throw new TessErrorException("NetworkIO assertion failed.");
        }
        if (output.int_mode)
        {
            Gather(input.int_array, output.int_array, output, scratch);
        }
        else
        {
            Gather(input.float_array, output.float_array, output, scratch);
        }
    }

    // convolve.cpp: the loops of Convolve::Forward. The window is walked with plain integers instead of a copy of the
    // StrideMap::Index per window position: a position is inside the image when its x and y are within the
    // maximum indices of its batch element, and its time step is t + x * (x increment) + y * (y increment). The
    // padding is drawn in the same order as before (x outer, y inner), so the random sequence is the same.
    private void Gather<T>(Generic2DArray<T> src, Generic2DArray<T> dest, NetworkIO output, NetworkScratch scratch)
        where T : struct
    {
        int yScale = 2 * half_y_ + 1;
        int ni = ni_;
        int incX = output.stride_map.TIncrement(FD_WIDTH);
        int incY = output.stride_map.TIncrement(FD_HEIGHT);
        int srcStride = src.Dim2;
        int destStride = dest.Dim2;
        ReadOnlySpan<T> srcData = src.Data;
        Span<T> destData = dest.Data;
        StrideMap.Index destIndex = new StrideMap.Index(output.stride_map);
        do
        {
            int t = destIndex.t;
            int x0 = destIndex.index(FD_WIDTH);
            int y0 = destIndex.index(FD_HEIGHT);
            int maxX = destIndex.MaxIndexOfDim(FD_WIDTH);
            int maxY = destIndex.MaxIndexOfDim(FD_HEIGHT);
            Span<T> destRow = destData.Slice(t * destStride, destStride);
            int outIx = 0;
            for (int x = -half_x_; x <= half_x_; ++x, outIx += yScale * ni)
            {
                int xx = x0 + x;
                if (xx < 0 || xx > maxX)
                {
                    output.Randomize(t, outIx, yScale * ni,
                        scratch.Randomizer ?? throw new InvalidOperationException("Convolve requires the randomizer of the scratch space for padding."));
                    continue;
                }
                int outIy = outIx;
                int srcT = t + x * incX - half_y_ * incY;
                for (int y = -half_y_; y <= half_y_; ++y, outIy += ni, srcT += incY)
                {
                    int yy = y0 + y;
                    if (yy < 0 || yy > maxY)
                    {
                        output.Randomize(t, outIy, ni,
                            scratch.Randomizer ?? throw new InvalidOperationException("Convolve requires the randomizer of the scratch space for padding."));
                        continue;
                    }
                    if (ni == 1)
                    {
                        destRow[outIy] = srcData[srcT * srcStride];
                    }
                    else
                    {
                        srcData.Slice(srcT * srcStride, ni).CopyTo(destRow.Slice(outIy, ni));
                    }
                }
            }
        } while (destIndex.Increment());
    }
}
