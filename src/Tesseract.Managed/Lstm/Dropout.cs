// Port of Tesseract 5.5.5 src/lstm/dropout.h and src/lstm/dropout.cpp.
//
// Ported: the constructor (with the std::invalid_argument of an invalid rate or dimension),
// IsValid, spec, DeSerialize, inference Forward.
//
// Not ported:
// - Serialize, DebugWeights, Backward.
// - Serialize, Backward.
using System;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>
/// dropout.h: Dropout. Placeholder for a dropout layer. A dropout layer only changes its input
/// while a network is trained. When a model is used for recognition, the layer passes its input
/// through unchanged, so models which contain a dropout layer can be loaded and used for
/// recognition. The layer stores two values in a model file: the dropout rate (float,
/// 0 &lt;= rate &lt; 1) and the dropout dimension (32 bit unsigned integer, 0 = single elements,
/// 1 = whole timesteps, 2 = whole features).
/// </summary>
internal sealed class Dropout : Network
{
    // dropout.h: dropout_rate_.
    private float dropout_rate_;

    // dropout.h: dropout_dim_. 0=elementwise, 1=temporal, 2=feature/channel.
    private uint dropout_dim_;

    // dropout.cpp: Dropout::Dropout.
    internal Dropout(string name, int ni, float dropout_rate, uint dropout_dim = 0)
        : base(NetworkType.NT_DROPOUT, name, ni, ni)
    {
        dropout_rate_ = dropout_rate;
        dropout_dim_ = dropout_dim;
        if (!IsValid(dropout_rate, dropout_dim))
        {
            throw new ArgumentException(
                "Invalid dropout layer. The rate must be in [0, 1), the dimension 0, 1 or 2.");
        }
    }

    // dropout.h: spec().
    internal override string Spec()
    {
        // %g gives a compact representation (eg "0.5") instead of the six-decimal
        // padding of std::to_string (eg "0.500000").
        string s = "Do" + GlibcPrintf.FormatG(dropout_rate_, 6);
        if (dropout_dim_ != 0)
        {
            s += "," + dropout_dim_.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return s;
    }

    // dropout.h: dropout_rate_ and dropout_dim_, read access for the tests.
    internal float DropoutRate => dropout_rate_;
    internal uint DropoutDim => dropout_dim_;

    // dropout.h: Dropout::IsValid.
    internal static bool IsValid(float dropout_rate, uint dropout_dim)
    {
        // The comparison is written so that it is false for NaN.
        return dropout_rate >= 0 && dropout_rate < 1 && dropout_dim <= 2;
    }

    // dropout.cpp: Dropout::DeSerialize. Reads from the given file. Returns false in case
    // of error.
    internal override bool DeSerialize(TFile fp)
    {
        if (!fp.DeSerialize(out float dropout_rate) || !fp.DeSerialize(out uint dropout_dim))
        {
            return false;
        }
        if (!IsValid(dropout_rate, dropout_dim))
        {
            // Reject a corrupt model.
            return false;
        }
        dropout_rate_ = dropout_rate;
        dropout_dim_ = dropout_dim;
        no_ = ni_;
        return true;
    }

    // dropout.cpp: Dropout::Forward. Runs forward propagation of activations on the input
    // line. See Network for a detailed discussion of the arguments.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        output.Resize(input, no_);
        for (int t = 0; t < input.Width(); ++t)
        {
            output.CopyTimeStepFrom(t, input, t);
        }
    }
}
