// Port of Tesseract 5.5.5 src/lstm/fullyconnected.h and src/lstm/fullyconnected.cpp.
//
// Ported: the constructor, OutputShape, spec, ChangeType, SetEnableTraining (the state
// machine; the InitBackward call of the transition to training is not available),
// DeSerialize (with the dimension check of the weight matrix), inference Forward, SetupForward,
// the activation helpers and the int8/float ForwardTimeStep paths.
//
// Not ported:
// - Training: InitWeights, RemapOutputs, ConvertToInt, Update, CountAlternators, Backward,
//   BackwardTimeStep, FinishBackward, and the source_t_ and external_source_ members.
// - Serialize, DebugWeights.
// - Training-only activation storage, transposed source and backward helpers.
using System;
using System.Diagnostics;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>fullyconnected.h: FullyConnected. A fully connected layer with one of the nonlinearities, or a softmax.</summary>
internal sealed class FullyConnected : Network
{
    // fullyconnected.h: weights_. Weight arrays of size [no, ni + 1].
    private readonly WeightMatrix weights_ = new WeightMatrix();

    // fullyconnected.cpp: FullyConnected::FullyConnected.
    internal FullyConnected(string name, int ni, int no, NetworkType type)
        : base(type, name, ni, no)
    {
    }

    // fullyconnected.h: weights_, read access for the LSTM, the tests and the dumps.
    internal WeightMatrix Weights => weights_;


    // fullyconnected.cpp: FullyConnected::OutputShape. Returns the shape output from the
    // network given an input shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape)
    {
        LossType loss_type = LossType.LT_NONE;
        if (type_ == NetworkType.NT_SOFTMAX)
        {
            loss_type = LossType.LT_CTC;
        }
        else if (type_ == NetworkType.NT_SOFTMAX_NO_CTC)
        {
            loss_type = LossType.LT_SOFTMAX;
        }
        else if (type_ == NetworkType.NT_LOGISTIC)
        {
            loss_type = LossType.LT_LOGISTIC;
        }
        StaticShape result = new StaticShape(input_shape);
        result.depth = no_;
        result.loss_type = loss_type;
        return result;
    }

    // fullyconnected.h: spec().
    internal override string Spec()
    {
        string spec;
        if (type_ == NetworkType.NT_TANH)
        {
            spec = "Ft" + I(no_);
        }
        else if (type_ == NetworkType.NT_LOGISTIC)
        {
            spec = "Fs" + I(no_);
        }
        else if (type_ == NetworkType.NT_RELU)
        {
            spec = "Fr" + I(no_);
        }
        else if (type_ == NetworkType.NT_LINEAR)
        {
            spec = "Fl" + I(no_);
        }
        else if (type_ == NetworkType.NT_POSCLIP)
        {
            spec = "Fp" + I(no_);
        }
        else if (type_ == NetworkType.NT_SYMCLIP)
        {
            spec = "Fn" + I(no_);
        }
        else if (type_ == NetworkType.NT_SOFTMAX)
        {
            spec = "Fc" + I(no_);
        }
        else
        {
            spec = "Fm" + I(no_);
        }
        return spec;
    }

    // fullyconnected.h: ChangeType. Changes the type to the given type. Used to commute a
    // softmax to a non-output type for adding on other networks.
    internal void ChangeType(NetworkType type)
    {
        type_ = type;
    }

    // fullyconnected.cpp: FullyConnected::SetEnableTraining. Suspends/Enables training by
    // setting the training_ flag.
    internal override void SetEnableTraining(TrainingState state)
    {
        if (state == TrainingState.TS_RE_ENABLE)
        {
            // Enable only from temp disabled.
            if (training_ == TrainingState.TS_TEMP_DISABLE)
            {
                training_ = TrainingState.TS_ENABLED;
            }
        }
        else if (state == TrainingState.TS_TEMP_DISABLE)
        {
            // Temp disable only from enabled.
            if (training_ == TrainingState.TS_ENABLED)
            {
                training_ = state;
            }
        }
        else
        {
            if (state == TrainingState.TS_ENABLED && training_ != TrainingState.TS_ENABLED)
            {
                // weights_.InitBackward() allocates the training deltas; training is not
                // ported, so a recognizer cannot be converted back to a trainer.
                throw new NotSupportedException("FullyConnected::SetEnableTraining(TS_ENABLED): training is not ported.");
            }
            training_ = state;
        }
    }

    // fullyconnected.cpp: FullyConnected::DeSerialize. Reads from the given file. Returns
    // false in case of error.
    internal override bool DeSerialize(TFile fp)
    {
        if (!weights_.DeSerialize(IsTraining(), fp, kernels_))
        {
            return false;
        }
        // The weight matrix must match the declared sizes (the second dimension
        // includes the bias column); otherwise Forward would read or write
        // outside the scratch buffers sized from ni_ and no_.
        if (weights_.Dim1 != no_ || weights_.Dim2 != ni_ + 1)
        {
            return false;
        }
        return true;
    }

    // fullyconnected.cpp: FullyConnected::Forward. Runs forward propagation of activations
    // on the input line. See Network for a detailed discussion of the arguments. Ported in
    // M1.6.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        int width = input.Width();
        if (type_ == NetworkType.NT_SOFTMAX)
        {
            output.ResizeFloat(input, no_);
        }
        else if (weights_.IsIntMode && !input.int_mode)
        {
            output.ResizeToMap(true, input.stride_map, no_);
            weights_.InitFloatFromInt();
        }
        else
        {
            output.Resize(input, no_);
        }

        SetupForward(input, input_transpose);
        // A float input row is read in place (ReadTimeStep of a float row is a plain copy), and a float output row is
        // computed in place (WriteTimeStep of a float row is a plain copy); only an int8 output needs the temporary line
        // for the conversion.
        bool floatOutput = !output.int_mode;
        using NetworkScratch.FloatVec tempLine = new NetworkScratch.FloatVec(floatOutput ? 0 : no_, scratch);
        Span<float> temp = tempLine.get;
        for (int t = 0; t < width; ++t)
        {
            Span<float> line = floatOutput ? output.f(t) : temp;
            if (input.int_mode)
            {
                ForwardTimeStep(input.i(t), line);
            }
            else
            {
                ForwardTimeStep(input.f(t), t, line);
            }
            if (!floatOutput)
            {
                output.WriteTimeStep(t, line);
            }
        }
        output.ZeroInvalidElements();
    }
    // fullyconnected.cpp: FullyConnected::SetupForward. Saves the input mode for reusable forward steps.
    internal void SetupForward(NetworkIO input, TransposedArray? inputTranspose)
    {
        // Upstream saves the input mode in int_mode_ here; the field was only used by assertions, and a field written
        // during Forward cannot live in a layer that engines share.
    }

    // fullyconnected.cpp: FullyConnected::ForwardTimeStep(const TFloat*, int, TFloat*).
    internal void ForwardTimeStep(ReadOnlySpan<float> input, int time, Span<float> outputLine)
    {
        weights_.MatrixDotVector(input, outputLine);
        ForwardTimeStep(outputLine);
    }

    // fullyconnected.cpp: FullyConnected::ForwardTimeStep(const int8_t*, TFloat*).
    internal void ForwardTimeStep(ReadOnlySpan<sbyte> input, Span<float> outputLine)
    {
        weights_.MatrixDotVector(input, outputLine);
        ForwardTimeStep(outputLine);
    }

    // fullyconnected.cpp: FullyConnected::ForwardTimeStep(TFloat*). Applies the configured activation.
    internal void ForwardTimeStep(Span<float> outputLine)
    {
        if (type_ == NetworkType.NT_TANH)
        {
            Functions.FuncInplaceGFunc(outputLine);
        }
        else if (type_ == NetworkType.NT_LOGISTIC)
        {
            Functions.FuncInplaceFFunc(outputLine);
        }
        else if (type_ == NetworkType.NT_POSCLIP)
        {
            Functions.FuncInplaceClipFFunc(outputLine);
        }
        else if (type_ == NetworkType.NT_SYMCLIP)
        {
            Functions.FuncInplaceClipGFunc(outputLine);
        }
        else if (type_ == NetworkType.NT_RELU)
        {
            Functions.FuncInplaceRelu(outputLine);
        }
        else if (type_ == NetworkType.NT_SOFTMAX || type_ == NetworkType.NT_SOFTMAX_NO_CTC)
        {
            Functions.SoftmaxInPlace(outputLine);
        }
        else if (type_ != NetworkType.NT_LINEAR)
        {
            throw new TessErrorException("Invalid fully-connected type.");
        }
    }

}
