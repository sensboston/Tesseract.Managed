// Port of Tesseract 5.5.5 src/lstm/series.h and src/lstm/series.cpp.
//
// Ported: the constructor, OutputShape, spec, SetupNeedsBackprop, XScaleFactor,
// CacheXScaleFactor, inference Forward.
//
// Not ported:
// - Training and network building: InitWeights, RemapOutputs, SplitAt, AppendSeries,
//   Backward.
// - Backward and training-only forward state.
using System;
using System.Text;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>series.h: Series. Runs networks in sequence, the output of each being the input of the next.</summary>
internal sealed class Series : Plumbing
{
    // series.cpp: Series::Series. ni_ and no_ will be set by AddToStack.
    internal Series(string name)
        : base(name)
    {
        type_ = NetworkType.NT_SERIES;
    }

    // series.cpp: Series::OutputShape. Returns the shape output from the network given an
    // input shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape)
    {
        StaticShape result = new StaticShape(input_shape);
        int stack_size = stack_.Count;
        for (int i = 0; i < stack_size; ++i)
        {
            result = stack_[i].OutputShape(result);
        }
        return result;
    }

    // series.h: spec().
    internal override string Spec()
    {
        StringBuilder spec = new StringBuilder("[");
        foreach (Network it in stack_)
        {
            spec.Append(it.Spec());
        }
        spec.Append(']');
        return spec.ToString();
    }

    // series.cpp: Series::SetupNeedsBackprop. Sets needs_to_backprop_ to needs_backprop
    // and returns true if needs_backprop || any weights in this network so the next layer
    // forward can be told to produce backprop for this layer if needed.
    internal override bool SetupNeedsBackprop(bool needs_backprop)
    {
        needs_to_backprop_ = needs_backprop;
        foreach (Network i in stack_)
        {
            needs_backprop = i.SetupNeedsBackprop(needs_backprop);
        }
        return needs_backprop;
    }

    // series.cpp: Series::XScaleFactor. Returns an integer reduction factor that the
    // network applies to the time sequence. Assumes that any 2-d is already eliminated.
    // Used for scaling bounding boxes of truth data.
    internal override int XScaleFactor()
    {
        int factor = 1;
        foreach (Network i in stack_)
        {
            factor *= i.XScaleFactor();
        }
        return factor;
    }

    // series.cpp: Series::CacheXScaleFactor. Provides the (minimum) x scale factor to the
    // network (of interest only to input units) so they can determine how to scale
    // bounding boxes.
    internal override void CacheXScaleFactor(int factor)
    {
        stack_[0].CacheXScaleFactor(factor);
    }

    // series.cpp: Series::Forward. Runs forward propagation of activations on the input
    // line. See Network for a detailed discussion of the arguments. Ported in M1.6.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        int stackSize = stack_.Count;
        if (stackSize <= 1)
        {
            throw new TessErrorException("ASSERT_HOST(stack_size > 1) in Series::Forward");
        }
        using NetworkScratch.IO buffer1 = new NetworkScratch.IO(input, scratch);
        using NetworkScratch.IO buffer2 = new NetworkScratch.IO(input, scratch);
        // Run each network in turn, giving the output of n as the input to n + 1,
        // with the final network providing the real output.
        stack_[0].Forward(debug, input, input_transpose, scratch, buffer1.get);
        for (int i = 1; i < stackSize; i += 2)
        {
            stack_[i].Forward(debug, buffer1.get, null, scratch,
                i + 1 < stackSize ? buffer2.get : output);
            if (i + 1 == stackSize)
            {
                return;
            }
            stack_[i + 1].Forward(debug, buffer2.get, null, scratch,
                i + 2 < stackSize ? buffer1.get : output);
        }
    }
}
