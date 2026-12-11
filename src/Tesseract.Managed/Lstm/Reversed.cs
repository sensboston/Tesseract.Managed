// Port of Tesseract 5.5.5 src/lstm/reversed.h and src/lstm/reversed.cpp.
//
// Ported: the constructor, OutputShape, spec, SetNetwork, inference Forward and ReverseData.
//
// Not ported:
// - Backward (training).
using System;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>reversed.h: Reversed. Runs its one network on the input reversed in x, in y, or transposed.</summary>
internal sealed class Reversed : Plumbing
{
    // reversed.cpp: Reversed::Reversed.
    internal Reversed(string name, NetworkType type)
        : base(name)
    {
        type_ = type;
    }

    // reversed.cpp: Reversed::OutputShape. Returns the shape output from the network
    // given an input shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape)
    {
        if (type_ == NetworkType.NT_XYTRANSPOSE)
        {
            StaticShape x_shape = new StaticShape(input_shape);
            x_shape.width = input_shape.height;
            x_shape.height = input_shape.width;
            x_shape = stack_[0].OutputShape(x_shape);
            x_shape.SetShape(x_shape.batch, x_shape.width, x_shape.height, x_shape.depth);
            return x_shape;
        }
        return stack_[0].OutputShape(input_shape);
    }

    // reversed.h: spec().
    internal override string Spec()
    {
        string spec = type_ == NetworkType.NT_XREVERSED ? "Rx" : (type_ == NetworkType.NT_YREVERSED ? "Ry" : "Txy");
        // For most simple cases, we will output Rx<net> or Ry<net> where <net> is
        // the network in stack_[0], but in the special case that <net> is an
        // LSTM, we will just output the LSTM's spec modified to take the reversal
        // into account. This is because when the user specified Lfy64, we actually
        // generated TxyLfx64, and if the user specified Lrx64 we actually
        // generated RxLfx64, and we want to display what the user asked for.
        string net_spec = stack_[0].Spec();
        if (net_spec.Length > 0 && net_spec[0] == 'L')
        {
            // Setup a from and to character according to the type of the reversal
            // such that the LSTM spec gets modified to the spec that the user
            // asked for
            char from = 'f';
            char to = 'r';
            if (type_ == NetworkType.NT_XYTRANSPOSE)
            {
                from = 'x';
                to = 'y';
            }
            // Change the from char to the to char.
            net_spec = net_spec.Replace(from, to);
            spec += net_spec;
            return spec;
        }
        spec += net_spec;
        return spec;
    }

    // reversed.cpp: Reversed::SetNetwork. Takes ownership of the given network to make it
    // the reversed one.
    internal void SetNetwork(Network network)
    {
        stack_.Clear();
        AddToStack(network);
    }

    // reversed.cpp: Reversed::Forward. Runs forward propagation of activations on the
    // input line. See Network for a detailed discussion of the arguments. Ported in M1.6.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        using NetworkScratch.IO reversedInput = new NetworkScratch.IO(input, scratch);
        ReverseData(input, reversedInput.get);
        using NetworkScratch.IO reversedOutput = new NetworkScratch.IO(input, scratch);
        stack_[0].Forward(debug, reversedInput.get, null, scratch, reversedOutput.get);
        ReverseData(reversedOutput.get, output);
    }
    // reversed.cpp: Reversed::ReverseData. Copies with the reversal selected by type_.
    private void ReverseData(NetworkIO src, NetworkIO dest)
    {
        if (type_ == NetworkType.NT_XREVERSED)
        {
            dest.CopyWithXReversal(src);
        }
        else if (type_ == NetworkType.NT_YREVERSED)
        {
            dest.CopyWithYReversal(src);
        }
        else
        {
            dest.CopyWithXYTranspose(src);
        }
    }

}
