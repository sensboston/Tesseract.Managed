// Port of Tesseract 5.5.5 src/lstm/lstm.h and src/lstm/lstm.cpp (M1.5: the structure of
// the layer, what the graph needs to load; the forward pass is M1.7, added below).
//
// Ported: WeightType, ceil_log2, the constructor, OutputShape, spec, SetEnableTraining (the
// state machine; the InitBackward call of the transition to training is not available),
// Forward and ResizeForward (M1.7), DeSerialize (with the consistency checks of na_, ns_, the gate dimensions and the
// softmax), Is2D.
//
// Not ported:
// - Training: InitWeights, RemapOutputs, ConvertToInt, Update, CountAlternators, Backward,
//   PrintW, PrintDW, DebugWeights, kErrClip.
// - Serialize.
// - The training parts of Forward (node_values_, state_) and the debug display.
using System;
using System.Diagnostics;
using Tesseract.Arch;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>lstm.h: LSTM. C++ Implementation of the LSTM class from lstm.py.</summary>
internal sealed class LSTM : Network
{
    // lstm.h: WeightType. Enum for the different weights in LSTM, to reduce some of the
    // I/O and setup code to loops. The elements of the enum correspond to elements of an
    // array of WeightMatrix or a corresponding array of NetworkIO.
    internal enum WeightType
    {
        CI,  // Cell Inputs.
        GI,  // Gate at the input.
        GF1, // Forget gate at the memory (1-d or looking back 1 timestep).
        GO,  // Gate at the output.
        GFS, // Forget gate at the memory, looking back in the other dimension.
        WT_COUNT // Number of WeightTypes.
    }

    // lstm.h: na_. Size of padded input to weight matrices = ni_ + no_ for 1-D operation
    // and ni_ + 2 * no_ for 2-D operation. Note that there is a phantom 1 input for the
    // bias that makes the weight matrices of size [na + 1][no].
    private int na_;

    // lstm.h: ns_. Number of internal states. Equal to no_ except for a softmax LSTM.
    // ns_ is NOT serialized, but is calculated from gate_weights_.
    private int ns_;

    // lstm.h: nf_. Number of additional feedback states. The softmax types feed back
    // additional output information on top of the ns_ internal states. In the case of a
    // binary-coded (EMBEDDED) softmax, nf_ < no_.
    private int nf_;

    // lstm.h: is_2d_. Flag indicating 2-D operation.
    private bool is_2d_;

    // lstm.h: gate_weights_. Gate weight arrays of size [na + 1, no].
    private readonly WeightMatrix[] gate_weights_ = new WeightMatrix[(int)WeightType.WT_COUNT];

    // lstm.h: softmax_. Used only if this is a softmax LSTM.
    private FullyConnected? softmax_;

    // lstm.cpp: ceil_log2. Calculate ceil(log2(n)). This is the portable branch of
    // upstream; the gcc branch (31 - __builtin_clz(n)) is undefined for n == 0, which a
    // valid model never has (an encoded softmax LSTM with no outputs).
    private static uint ceil_log2(uint n)
    {
        if (n == 0)
        {
            return uint.MaxValue;
        }
        if (n == 1)
        {
            return 0;
        }
        uint val = n;
        uint l2 = 0;
        while (val > 1)
        {
            val >>= 1;
            l2++;
        }
        // Round up if n is not a power of 2.
        return (n == (1u << (int)l2)) ? l2 : l2 + 1;
    }

    // lstm.cpp: LSTM::LSTM. Constructor for NT_LSTM (regular 1 or 2-d LSTM),
    // NT_LSTM_SOFTMAX (LSTM with additional softmax layer included and fed back into the
    // input at the next timestep), or NT_LSTM_SOFTMAX_ENCODED (as LSTM_SOFTMAX, but the
    // feedback is binary encoded instead of categorical) only. 2-d and bidi softmax LSTMs
    // are not rejected, but are impossible to build in the conventional way because the
    // output feedback both forwards and backwards in time does become impossible.
    internal LSTM(string name, int ni, int ns, int no, bool two_dimensional, NetworkType type)
        : base(type, name, ni, no)
    {
        na_ = ni + ns;
        ns_ = ns;
        nf_ = 0;
        is_2d_ = two_dimensional;
        softmax_ = null;
        for (int w = 0; w < gate_weights_.Length; ++w)
        {
            gate_weights_[w] = new WeightMatrix();
        }
        if (two_dimensional)
        {
            na_ += ns_;
        }
        if (type_ == NetworkType.NT_LSTM || type_ == NetworkType.NT_LSTM_SUMMARY)
        {
            nf_ = 0;
            // networkbuilder ensures this is always true.
            if (no != ns)
            {
                throw new TessErrorException("ASSERT_HOST(no == ns) in LSTM::LSTM");
            }
        }
        else if (type_ == NetworkType.NT_LSTM_SOFTMAX || type_ == NetworkType.NT_LSTM_SOFTMAX_ENCODED)
        {
            nf_ = type_ == NetworkType.NT_LSTM_SOFTMAX ? no_ : unchecked((int)ceil_log2((uint)no_));
            softmax_ = new FullyConnected("LSTM Softmax", ns_, no_, NetworkType.NT_SOFTMAX);
        }
        else
        {
            TessLog.TPrintf(I((int)type) + " is invalid type of LSTM!\n");
            throw new TessErrorException("ASSERT_HOST(false) in LSTM::LSTM: invalid type");
        }
        na_ += nf_;
    }

    // lstm.h: Is2D(). Returns true of this is a 2-d lstm.
    internal bool Is2D() => is_2d_;

    // lstm.h: na_, ns_ and nf_, read access for the tests and the dumps.
    internal int Na => na_;
    internal int Ns => ns_;
    internal int Nf => nf_;

    // lstm.h: gate_weights_[w], read access for the tests and the dumps.
    internal WeightMatrix GateWeights(WeightType w) => gate_weights_[(int)w];

    // lstm.h: softmax_, read access for the tests and the dumps.
    internal FullyConnected? Softmax => softmax_;

    // lstm.cpp: LSTM::OutputShape. Returns the shape output from the network given an
    // input shape (which may be partially unknown ie zero).
    internal override StaticShape OutputShape(StaticShape input_shape)
    {
        StaticShape result = new StaticShape(input_shape);
        result.depth = no_;
        if (type_ == NetworkType.NT_LSTM_SUMMARY)
        {
            result.width = 1;
        }
        if (softmax_ != null)
        {
            return softmax_.OutputShape(result);
        }
        return result;
    }

    // lstm.h: spec().
    internal override string Spec()
    {
        string spec = string.Empty;
        if (type_ == NetworkType.NT_LSTM)
        {
            spec += "Lfx" + I(ns_);
        }
        else if (type_ == NetworkType.NT_LSTM_SUMMARY)
        {
            spec += "Lfxs" + I(ns_);
        }
        else if (type_ == NetworkType.NT_LSTM_SOFTMAX)
        {
            spec += "LS" + I(ns_);
        }
        else if (type_ == NetworkType.NT_LSTM_SOFTMAX_ENCODED)
        {
            spec += "LE" + I(ns_);
        }
        if (softmax_ != null)
        {
            spec += softmax_.Spec();
        }
        return spec;
    }

    // lstm.cpp: LSTM::SetEnableTraining. Suspends/Enables training by setting the
    // training_ flag. Serialize and DeSerialize only operate on the run-time data if state
    // is false.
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
                // gate_weights_[w].InitBackward() allocates the training deltas; training
                // is not ported, so a recognizer cannot be converted back to a trainer.
                throw new NotSupportedException("LSTM::SetEnableTraining(TS_ENABLED): training is not ported.");
            }
            training_ = state;
        }
        if (softmax_ != null)
        {
            softmax_.SetEnableTraining(state);
        }
    }

    // lstm.cpp: LSTM::DeSerialize. Reads from the given file. Returns false in case of
    // error.
    internal override bool DeSerialize(TFile fp)
    {
        if (!fp.DeSerialize(out na_))
        {
            return false;
        }
        if (type_ == NetworkType.NT_LSTM_SOFTMAX)
        {
            nf_ = no_;
        }
        else if (type_ == NetworkType.NT_LSTM_SOFTMAX_ENCODED)
        {
            nf_ = unchecked((int)ceil_log2((uint)no_));
        }
        else
        {
            nf_ = 0;
        }
        is_2d_ = false;
        for (int w = 0; w < (int)WeightType.WT_COUNT; ++w)
        {
            if (w == (int)WeightType.GFS && !Is2D())
            {
                continue;
            }
            if (!gate_weights_[w].DeSerialize(IsTraining(), fp, kernels_))
            {
                return false;
            }
            if (w == (int)WeightType.CI)
            {
                ns_ = gate_weights_[(int)WeightType.CI].NumOutputs;
                is_2d_ = na_ - nf_ == ni_ + 2 * ns_;
            }
        }
        // The deserialized dimensions must be mutually consistent: the forward
        // pass sizes its buffers from na_, no_ and ns_ while the gate matrices
        // drive their own dimensions.
        if (na_ != ni_ + nf_ + (is_2d_ ? 2 : 1) * ns_)
        {
            return false;
        }
        for (int w = 0; w < (int)WeightType.WT_COUNT; ++w)
        {
            if (w == (int)WeightType.GFS && !Is2D())
            {
                continue;
            }
            if (gate_weights_[w].Dim1 != ns_ || gate_weights_[w].Dim2 != na_ + 1)
            {
                return false;
            }
        }
        if ((type_ == NetworkType.NT_LSTM || type_ == NetworkType.NT_LSTM_SUMMARY) && ns_ != no_)
        {
            return false;
        }
        softmax_ = null;
        if (type_ == NetworkType.NT_LSTM_SOFTMAX || type_ == NetworkType.NT_LSTM_SOFTMAX_ENCODED)
        {
            Network? network = Network.CreateFromFile(fp, kernels_);
            FullyConnected? softmax = network as FullyConnected;
            if (softmax == null || softmax.NumInputs() != ns_ ||
                softmax.NumOutputs() != no_)
            {
                return false;
            }
            softmax_ = softmax;
        }
        return true;
    }

    // lstm.cpp: kStateClip. Clip to this range for the state.
    private const float kStateClip = 100.0f;

    // lstm.cpp: LSTM::Forward. Runs forward propagation of activations on the input line.
    // See Network for a detailed discussion of the arguments. The training-only parts (the
    // saving of node_values_ and state_) and the debug display are not ported; the OpenMP
    // sections of upstream run serially.
    internal override void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output)
    {
        // Upstream keeps source_, which_fg_, input_map and input_width_ as members of the layer (used by Backward).
        // They are state of one forward pass, so here they are locals or buffers of the scratch space: a layer that
        // several engines share is not written during Forward. which_fg_ (2-d max-pool state, backward only) is dropped.
        StrideMap input_map = input.stride_map;
        if (softmax_ != null)
        {
            output.ResizeFloat(input, no_);
        }
        else if (type_ == NetworkType.NT_LSTM_SUMMARY)
        {
            output.ResizeXTo1(input, no_);
        }
        else
        {
            output.Resize(input, no_);
        }
        // Input padded with previous output of size [width, na] (upstream: source_).
        NetworkScratch.IO sourceLease = default;
        sourceLease.Resize(input, gate_weights_[(int)WeightType.CI].RoundInputs(na_), scratch);
        NetworkIO source = sourceLease.get;
        // Temporary storage of forward computation for each gate.
        int WT_COUNT = (int)WeightType.WT_COUNT;
        NetworkScratch.FloatVec[] temp_lines = new NetworkScratch.FloatVec[WT_COUNT];
        NetworkScratch.FloatVec curr_state = default;
        NetworkScratch.FloatVec curr_output = default;
        NetworkScratch.FloatVec[]? states = null;
        NetworkScratch.FloatVec[]? outputs = null;
        NetworkScratch.FloatVec softmax_output = default;
        NetworkScratch.IO int_output = default;
        NetworkScratch.FloatVec curr_input = default;
        try
        {
            // Upstream rounds ns_ up to the outputs per register of the int8 kernel; they are 1 for every kernel here.
            int ro = ns_;
            for (int w = 0; w < WT_COUNT; ++w)
            {
                temp_lines[w].Init(ns_, ro, scratch);
            }
            // Single timestep buffers for the current/recurrent output and state.
            curr_state.Init(ns_, scratch);
            Functions.ZeroVector(curr_state.get.Slice(0, ns_));
            curr_output.Init(ns_, scratch);
            Functions.ZeroVector(curr_output.get.Slice(0, ns_));
            // Rotating buffers of width buf_width allow storage of the state and output
            // for the other dimension, used only when working in true 2D mode. The width
            // is enough to hold an entire strip of the major direction.
            int buf_width = Is2D() ? input_map.Size(FlexDimensions.FD_WIDTH) : 1;
            if (Is2D())
            {
                states = new NetworkScratch.FloatVec[buf_width];
                outputs = new NetworkScratch.FloatVec[buf_width];
                for (int i = 0; i < buf_width; ++i)
                {
                    states[i].Init(ns_, scratch);
                    Functions.ZeroVector(states[i].get.Slice(0, ns_));
                    outputs[i].Init(ns_, scratch);
                    Functions.ZeroVector(outputs[i].get.Slice(0, ns_));
                }
            }
            // Used only if a softmax LSTM.
            if (softmax_ != null)
            {
                softmax_output.Init(no_, scratch);
                Functions.ZeroVector(softmax_output.get.Slice(0, no_));
                int rounded_softmax_inputs = gate_weights_[(int)WeightType.CI].RoundInputs(ns_);
                if (input.int_mode)
                {
                    int_output.Resize2d(true, 1, rounded_softmax_inputs, scratch);
                }
                softmax_.SetupForward(input, null);
            }
            curr_input.Init(na_, scratch);
            StrideMap.Index src_index = new StrideMap.Index(input_map);
            // Used only by NT_LSTM_SUMMARY.
            StrideMap.Index dest_index = new StrideMap.Index(output.stride_map);
            do
            {
                int t = src_index.t;
                // True if there is a valid old state for the 2nd dimension.
                bool valid_2d = Is2D();
                if (valid_2d)
                {
                    StrideMap.Index dim_index = src_index;
                    if (!dim_index.AddOffset(-1, FlexDimensions.FD_HEIGHT))
                    {
                        valid_2d = false;
                    }
                }
                // Index of the 2-D revolving buffers (outputs, states).
                int mod_t = Helpers.Modulo(t, buf_width); // Current timestep.
                // Setup the padded input in source.
                source.CopyTimeStepGeneral(t, 0, ni_, input, t, 0);
                if (softmax_ != null)
                {
                    source.WriteTimeStepPart(t, ni_, nf_, softmax_output.get);
                }
                source.WriteTimeStepPart(t, ni_ + nf_, ns_, curr_output.get);
                if (Is2D())
                {
                    source.WriteTimeStepPart(t, ni_ + nf_ + ns_, ns_, outputs![mod_t].get);
                }
                if (!source.int_mode)
                {
                    source.ReadTimeStep(t, curr_input.get);
                }
                // Matrix multiply the inputs with the source.
                // Cell inputs.
                Span<float> ci = temp_lines[(int)WeightType.CI].get;
                GateDotVector(source, WeightType.CI, t, curr_input.get, ci);
                Functions.FuncInplaceGFunc(ci.Slice(0, ns_));
                // Input Gates.
                Span<float> gi = temp_lines[(int)WeightType.GI].get;
                GateDotVector(source, WeightType.GI, t, curr_input.get, gi);
                Functions.FuncInplaceFFunc(gi.Slice(0, ns_));
                // 1-D forget gates.
                Span<float> gf1 = temp_lines[(int)WeightType.GF1].get;
                GateDotVector(source, WeightType.GF1, t, curr_input.get, gf1);
                Functions.FuncInplaceFFunc(gf1.Slice(0, ns_));
                // 2-D forget gates.
                Span<float> gfs = temp_lines[(int)WeightType.GFS].get;
                if (Is2D())
                {
                    GateDotVector(source, WeightType.GFS, t, curr_input.get, gfs);
                    Functions.FuncInplaceFFunc(gfs.Slice(0, ns_));
                }
                // Output gates.
                Span<float> go = temp_lines[(int)WeightType.GO].get;
                GateDotVector(source, WeightType.GO, t, curr_input.get, go);
                Functions.FuncInplaceFFunc(go.Slice(0, ns_));

                Span<float> state = curr_state.get.Slice(0, ns_);
                Span<float> curr_out = curr_output.get.Slice(0, ns_);
                // Apply forget gate to state.
                Functions.MultiplyVectorsInPlace(gf1.Slice(0, ns_), state);
                if (Is2D())
                {
                    // Max-pool the forget gates (in 2-d) instead of blindly adding.
                    if (valid_2d)
                    {
                        ReadOnlySpan<float> stepped_state = states![mod_t].get;
                        for (int i = 0; i < ns_; ++i)
                        {
                            if (gf1[i] < gfs[i])
                            {
                                state[i] = gfs[i] * stepped_state[i];
                            }
                        }
                    }
                }
                Functions.MultiplyAccumulate(ci.Slice(0, ns_), gi.Slice(0, ns_), state);
                // Clip curr_state to a sane range.
                Functions.ClipVector(state, -kStateClip, kStateClip);
                Functions.FuncMultiplyHFunc(state, go.Slice(0, ns_), curr_out);
                if (softmax_ != null)
                {
                    Span<float> sm = softmax_output.get.Slice(0, no_);
                    if (input.int_mode)
                    {
                        int_output.get.WriteTimeStepPart(0, 0, ns_, curr_out);
                        softmax_.ForwardTimeStep(int_output.get.i(0), sm);
                    }
                    else
                    {
                        softmax_.ForwardTimeStep(curr_out, t, sm);
                    }
                    output.WriteTimeStep(t, sm);
                    if (type_ == NetworkType.NT_LSTM_SOFTMAX_ENCODED)
                    {
                        Functions.CodeInBinary(sm, nf_);
                    }
                }
                else if (type_ == NetworkType.NT_LSTM_SUMMARY)
                {
                    // Output only at the end of a row.
                    if (src_index.IsLast(FlexDimensions.FD_WIDTH))
                    {
                        output.WriteTimeStep(dest_index.t, curr_out);
                        dest_index.Increment();
                    }
                }
                else
                {
                    output.WriteTimeStep(t, curr_out);
                }
                // Save states for use by the 2nd dimension only if needed.
                if (Is2D())
                {
                    Functions.CopyVector(state, states![mod_t].get);
                    Functions.CopyVector(curr_out, outputs![mod_t].get);
                }
                // Always zero the states at the end of every row, but only for the major
                // direction. The 2-D state remains intact.
                if (src_index.IsLast(FlexDimensions.FD_WIDTH))
                {
                    Functions.ZeroVector(state);
                    Functions.ZeroVector(curr_out);
                }
            }
            while (src_index.Increment());
        }
        finally
        {
            sourceLease.Dispose();
            curr_input.Dispose();
            int_output.Dispose();
            softmax_output.Dispose();
            if (outputs != null && states != null)
            {
                for (int i = outputs.Length - 1; i >= 0; --i)
                {
                    outputs[i].Dispose();
                    states[i].Dispose();
                }
            }
            curr_output.Dispose();
            curr_state.Dispose();
            for (int w = temp_lines.Length - 1; w >= 0; --w)
            {
                temp_lines[w].Dispose();
            }
        }
    }

    // lstm.cpp: LSTM::Forward, the gate_weights_[w].MatrixDotVector(source.i(t) or
    // curr_input, temp_lines[w]) calls.
    private void GateDotVector(NetworkIO source, WeightType w, int t, ReadOnlySpan<float> curr_input, Span<float> temp_line)
    {
        if (source.int_mode)
        {
            gate_weights_[(int)w].MatrixDotVector(source.i(t), temp_line);
        }
        else
        {
            gate_weights_[(int)w].MatrixDotVector(curr_input, temp_line);
        }
    }
}
