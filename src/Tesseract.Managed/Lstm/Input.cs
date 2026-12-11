// Port of Tesseract 5.5.5 src/lstm/input.h and src/lstm/input.cpp.
//
// Ported: constructors, spec, InputShape, OutputShape, DeSerialize, XScaleFactor,
// CacheXScaleFactor, Forward, PrepareLSTMInputs, PreparePixInput (M1.8).
//
// Not ported:
// - Serialize, Backward.
using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>input.h: Input. The input layer: it fixes the shape of the image the network expects.</summary>
internal sealed class Input : Network
{
    // input.h: shape_. Input shape determines how images are dealt with.
    private StaticShape shape_ = new StaticShape();

    // input.cpp: kMaxInputHeight. Max height for variable height inputs before scaling anyway.
    internal const int kMaxInputHeight = 48;

    // input.h: cached_x_scale_. Cached total network x scale factor for scaling bounding
    // boxes.
    private int cached_x_scale_;

    // input.cpp: Input::Input(const std::string&, int, int).
    internal Input(string name, int ni, int no)
        : base(NetworkType.NT_INPUT, name, ni, no)
    {
        cached_x_scale_ = 1;
    }

    // input.cpp: Input::Input(const std::string&, const StaticShape&).
    internal Input(string name, StaticShape shape)
        : base(NetworkType.NT_INPUT, name, shape.height, shape.depth)
    {
        shape_ = new StaticShape(shape);
        cached_x_scale_ = 1;
        if (shape.height == 1)
        {
            ni_ = shape.depth;
        }
    }

    // input.h: spec().
    internal override string Spec()
    {
        return I(shape_.batch) + "," + I(shape_.height) + "," + I(shape_.width) + "," + I(shape_.depth);
    }

    // input.h: InputShape(). Returns the required shape input to the network.
    internal override StaticShape InputShape() => new StaticShape(shape_);

    // input.h: OutputShape(). Returns the shape output from the network given an input
    // shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape) => new StaticShape(shape_);

    // input.cpp: Input::DeSerialize. Reads from the given file. Returns false in case of
    // error.
    internal override bool DeSerialize(TFile fp)
    {
        return shape_.DeSerialize(fp);
    }

    // input.cpp: Input::XScaleFactor. Returns an integer reduction factor that the network
    // applies to the time sequence. Assumes that any 2-d is already eliminated. Used for
    // scaling bounding boxes of truth data.
    internal override int XScaleFactor()
    {
        return 1;
    }

    // input.cpp: Input::CacheXScaleFactor. Provides the (minimum) x scale factor to the
    // network (of interest only to input units) so they can determine how to scale
    // bounding boxes.
    internal override void CacheXScaleFactor(int factor)
    {
        cached_x_scale_ = factor;
    }

    // input.h: cached_x_scale_, read access for the tests.
    internal int CachedXScale => cached_x_scale_;

    // input.cpp: Input::Forward. Runs forward propagation of activations on the input
    // line. See Network for a detailed discussion of the arguments.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        output.Resize(input, input.NumFeatures());
        for (int t = 0; t < input.Width(); ++t)
        {
            output.CopyTimeStepFrom(t, input, t);
        }
    }

    // input.cpp: Input::PrepareLSTMInputs. Creates and returns a Pix of appropriate size for
    // the network from the image_data. image_scale returns the image scale factor used.
    // Returns null on error.
    internal static Pix? PrepareLSTMInputs(ImageData image_data, Network network, int min_width,
                                           out float image_scale)
    {
        // Note that NumInputs() is defined as input image height.
        int target_height = network.NumInputs();
        Pix? pix = image_data.PreScale(target_height, kMaxInputHeight, out image_scale, out int width,
                                       out int height, null);
        if (pix == null)
        {
            TessLog.TPrintf("Bad pix from ImageData!\n");
            return null;
        }
        if (width < min_width || height < min_width)
        {
            TessLog.TPrintf("Image too small to scale!! (" + I(width) + "x" + I(height) + " vs min width of " +
                            I(min_width) + ")\n");
            return null;
        }
        return pix;
    }

    // input.cpp: Input::PreparePixInput. Converts the given pix to a NetworkIO of height and
    // depth appropriate to the given StaticShape:
    // If depth == 3, convert to 24 bit color, otherwise normalized grey.
    // Scale to target height, if the shape's height is > 1, or its depth if the height == 1.
    // If height == 0 then no scaling.
    internal static void PreparePixInput(StaticShape shape, Pix pix, TRand randomizer, NetworkIO input)
    {
        bool color = shape.depth == 3;
        Pix var_pix = pix;
        int depth = var_pix.Depth;
        Pix normed_pix;
        // On input to BaseAPI, an image is forced to be 1, 8 or 24 bit, without colormap, so
        // we just have to deal with depth conversion here.
        if (color)
        {
            // Force RGB.
            if (depth == 32)
            {
                normed_pix = Pix.Clone(var_pix);
            }
            else
            {
                normed_pix = var_pix.ConvertTo32();
            }
        }
        else
        {
            // Convert non-8-bit images to 8 bit.
            if (depth == 8)
            {
                normed_pix = Pix.Clone(var_pix);
            }
            else
            {
                normed_pix = var_pix.ConvertTo8(false);
            }
        }
        int height = normed_pix.Height;
        int target_height = shape.height;
        if (target_height == 1)
        {
            target_height = shape.depth;
        }
        if (target_height != 0 && target_height != height)
        {
            // Get the scaled image.
            float im_factor = (float)target_height / height;
            Pix scaled_pix = normed_pix.Scale(im_factor, im_factor);
            normed_pix = scaled_pix;
        }
        input.FromPix(shape, normed_pix, randomizer);
    }
}
