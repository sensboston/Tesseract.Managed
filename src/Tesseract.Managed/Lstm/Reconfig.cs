// Port of Tesseract 5.5.5 src/lstm/reconfig.h and src/lstm/reconfig.cpp.
//
// Ported: the constructor, OutputShape, spec, XScaleFactor, DeSerialize (with the
// parameter and overflow checks), Forward.
//
// Not ported:
// - Serialize, Backward.
using System;
using Tesseract.CCUtil;
using static Tesseract.Lstm.FlexDimensions;

namespace Tesseract.Lstm;

/// <summary>reconfig.h: Reconfig. Reconfigures (scales down) x and y, making the output deeper.</summary>
internal class Reconfig : Network
{
    // reconfig.h: x_scale_. Non-serialized data used during forward/backward passes.
    protected int x_scale_;

    // reconfig.h: y_scale_.
    protected int y_scale_;

    // reconfig.cpp: Reconfig::Reconfig.
    internal Reconfig(string name, int ni, int x_scale, int y_scale)
        : base(NetworkType.NT_RECONFIG, name, ni, ni * x_scale * y_scale)
    {
        x_scale_ = x_scale;
        y_scale_ = y_scale;
    }

    // reconfig.cpp: Reconfig::OutputShape. Returns the shape output from the network
    // given an input shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape)
    {
        StaticShape result = new StaticShape(input_shape);
        result.height = result.height / y_scale_;
        result.width = result.width / x_scale_;
        if (type_ != NetworkType.NT_MAXPOOL)
        {
            result.depth = result.depth * y_scale_ * x_scale_;
        }
        return result;
    }

    // reconfig.h: spec().
    internal override string Spec()
    {
        return "S" + I(y_scale_) + "," + I(x_scale_);
    }

    // reconfig.h: x_scale_ and y_scale_, read access for the tests.
    internal int XScale => x_scale_;
    internal int YScale => y_scale_;

    // reconfig.cpp: Reconfig::XScaleFactor. Returns an integer reduction factor that the
    // network applies to the time sequence. Assumes that any 2-d is already eliminated.
    // Used for scaling bounding boxes of truth data.
    internal override int XScaleFactor()
    {
        return x_scale_;
    }

    // reconfig.cpp: Reconfig::DeSerialize. Reads from the given file. Returns false in
    // case of error.
    internal override bool DeSerialize(TFile fp)
    {
        if (!fp.DeSerialize(out x_scale_))
        {
            return false;
        }
        if (!fp.DeSerialize(out y_scale_))
        {
            return false;
        }
        if (x_scale_ <= 0 || y_scale_ <= 0 || ni_ <= 0)
        {
            TessLog.TPrintf("Error: invalid Reconfig parameters: ni=" + I(ni_) + " x_scale=" + I(x_scale_) +
                            " y_scale=" + I(y_scale_) + "\n");
            return false;
        }
        long xs = x_scale_;
        long ys = y_scale_;
        // Stepwise overflow check: ni_ * x_scale_ * y_scale_ must fit in int.
        long xsys = xs * ys;
        if (ni_ > int.MaxValue / xsys)
        {
            TessLog.TPrintf("Error: Reconfig output-channel count overflows: ni=" + I(ni_) + " x_scale=" + I(x_scale_) +
                            " y_scale=" + I(y_scale_) + "\n");
            return false;
        }
        no_ = (int)(ni_ * xsys);
        return true;
    }

    // reconfig.cpp: Reconfig::Forward. Runs forward propagation of activations on the
    // input line. See Network for a detailed discussion of the arguments.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        output.ResizeScaled(input, x_scale_, y_scale_, no_);
        StrideMap.Index destIndex = new StrideMap.Index(output.stride_map);
        do
        {
            int outT = destIndex.t;
            StrideMap.Index srcIndex = new StrideMap.Index(input.stride_map,
                destIndex.index(FD_BATCH), destIndex.index(FD_HEIGHT) * y_scale_,
                destIndex.index(FD_WIDTH) * x_scale_);
            for (int x = 0; x < x_scale_; ++x)
            {
                for (int y = 0; y < y_scale_; ++y)
                {
                    StrideMap.Index srcXY = srcIndex;
                    if (srcXY.AddOffset(x, FD_WIDTH) && srcXY.AddOffset(y, FD_HEIGHT))
                    {
                        output.CopyTimeStepGeneral(outT, (x * y_scale_ + y) * ni_, ni_, input, srcXY.t, 0);
                    }
                }
            }
        } while (destIndex.Increment());
    }
}
