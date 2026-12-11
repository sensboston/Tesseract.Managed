// Port of Tesseract 5.5.5 src/lstm/network.h and src/lstm/network.cpp (M1.5: the graph
// without the forward pass).
//
// Ported: NetworkType, NetworkFlags, TrainingState, kTypeNames, the two constructors, the
// accessors (type, IsTraining, needs_to_backprop, num_weights, NumInputs, NumOutputs, name,
// TestFlag, IsPlumbingType), the default InputShape and OutputShape, the default
// XScaleFactor and CacheXScaleFactor, SetEnableTraining, SetNetworkFlags, SetRandomizer,
// SetupNeedsBackprop, getNetworkType and CreateFromFile (the factory that reads the common
// header and dispatches to the layer DeSerialize).
//
// Not ported:
// - Forward is declared here; non-LSTM inference layers are implemented in M1.6.
//   LSTM::Forward remains a NotImplementedException until M1.7.
// - Training: InitWeights, RemapOutputs, ConvertToInt, Update, CountAlternators, Backward,
//   Random. Recognition models are loaded, never trained or converted here.
// - Serialize: models are not written.
// - DebugWeights, DisplayForward, DisplayBackward, ClearWindow, DisplayImage and the
//   ScrollView members forward_win_ and backward_win_: GRAPHICS_DISABLED debug display.
// - NT_TENSORFLOW: as upstream, CreateFromFile reports "Unsupported TensorFlow model" and
//   fails. There is no TFNetwork class.
using System;
using System.Globalization;
using Tesseract.Arch;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>network.h: NetworkType. The serialized type codes of the layers.</summary>
internal enum NetworkType
{
    NT_NONE,      // The naked base class.
    NT_INPUT,     // Inputs from an image.
    // Plumbing networks combine other networks or rearrange the inputs.
    NT_CONVOLVE,   // Duplicates inputs in a sliding window neighborhood.
    NT_MAXPOOL,    // Chooses the max result from a rectangle.
    NT_PARALLEL,   // Runs networks in parallel.
    NT_REPLICATED, // Runs identical networks in parallel.
    NT_PAR_RL_LSTM, // Runs LTR and RTL LSTMs in parallel.
    NT_PAR_UD_LSTM, // Runs Up and Down LSTMs in parallel.
    NT_PAR_2D_LSTM, // Runs 4 LSTMs in parallel.
    NT_SERIES,      // Executes a sequence of layers.
    NT_RECONFIG,    // Scales the time/y size but makes the output deeper.
    NT_XREVERSED,   // Reverses the x direction of the inputs/outputs.
    NT_YREVERSED,   // Reverses the y-direction of the inputs/outputs.
    NT_XYTRANSPOSE, // Transposes x and y (for just a single op).
    // Functional networks actually calculate stuff.
    NT_LSTM,           // Long-Short-Term-Memory block.
    NT_LSTM_SUMMARY,   // LSTM that only keeps its last output.
    NT_LOGISTIC,       // Fully connected logistic nonlinearity.
    NT_POSCLIP,        // Fully connected rect lin version of logistic.
    NT_SYMCLIP,        // Fully connected rect lin version of tanh.
    NT_TANH,           // Fully connected with tanh nonlinearity.
    NT_RELU,           // Fully connected with rectifier nonlinearity.
    NT_LINEAR,         // Fully connected with no nonlinearity.
    NT_SOFTMAX,        // Softmax uses exponential normalization, with CTC.
    NT_SOFTMAX_NO_CTC, // Softmax uses exponential normalization, no CTC.
    // The SOFTMAX LSTMs both have an extra softmax layer on top, but inside, with
    // the outputs fed back to the input of the LSTM at the next timestep.
    // The ENCODED version binary encodes the softmax outputs, providing a more
    // compact feedback signal.
    NT_LSTM_SOFTMAX,         // 1-d LSTM with built-in fully connected softmax.
    NT_LSTM_SOFTMAX_ENCODED, // 1-d LSTM with built-in binary encoded softmax.
    // A TensorFlow graph encapsulated as a Tesseract network.
    NT_TENSORFLOW,
    // A dropout layer.
    NT_DROPOUT,

    NT_COUNT // Array size.
}

/// <summary>network.h: NetworkFlags. Bit values of Network.network_flags_.</summary>
internal enum NetworkFlags
{
    // Network forward/backprop behavior.
    NF_LAYER_SPECIFIC_LR = 64, // Separate learning rate for each layer.
    NF_ADAM = 128,             // Weight-specific learning rate.
}

/// <summary>network.h: TrainingState. State of training and desired state used in SetEnableTraining.</summary>
internal enum TrainingState
{
    // Valid states of training_.
    TS_DISABLED,     // Disabled permanently.
    TS_ENABLED,      // Enabled for backprop and to write a training dump.
    TS_TEMP_DISABLE, // Temporarily disabled to write a recognition dump.
    // Valid only for SetEnableTraining.
    TS_RE_ENABLE, // Re-Enable from TS_TEMP_DISABLE, but not TS_DISABLED.
}

/// <summary>network.h: Network. Base class for the layers of an LSTM network graph.</summary>
internal abstract class Network
{
    // network.cpp: kTypeNames. String names corresponding to the NetworkType enum.
    // Names used in Serialization to allow re-ordering/addition/deletion of
    // layer types in NetworkType without invalidating existing network files.
    private static readonly string[] kTypeNames =
    {
        "Invalid",     "Input",
        "Convolve",    "Maxpool",
        "Parallel",    "Replicated",
        "ParBidiLSTM", "DepParUDLSTM",
        "Par2dLSTM",   "Series",
        "Reconfig",    "RTLReversed",
        "TTBReversed", "XYTranspose",
        "LSTM",        "SummLSTM",
        "Logistic",    "LinLogistic",
        "LinTanh",     "Tanh",
        "Relu",        "Linear",
        "Softmax",     "SoftmaxNoCTC",
        "LSTMSoftmax", "LSTMBinarySoftmax",
        "TensorFlow",  "Dropout",
    };

    // network.h: type_. Type of the derived network class.
    protected NetworkType type_;

    // network.h: training_. Are we currently training?
    protected TrainingState training_;

    // network.h: needs_to_backprop_. This network needs to output back_deltas.
    protected bool needs_to_backprop_;

    // network.h: network_flags_. Behavior control flags in NetworkFlags.
    protected int network_flags_;

    // network.h: ni_. Number of input values.
    protected int ni_;

    // network.h: no_. Number of output values.
    protected int no_;

    // network.h: num_weights_. Number of weights in this and sub-network.
    protected int num_weights_;

    // network.h: name_. A unique name for this layer.
    protected string name_;

    // The kernels the weights of this layer and its children use; set by CreateFromFile before DeSerialize. Not part of
    // upstream (there the selection is process wide).
    protected KernelSet? kernels_;

    // network.cpp: Network::Network().
    protected Network()
    {
        type_ = NetworkType.NT_NONE;
        training_ = TrainingState.TS_ENABLED;
        needs_to_backprop_ = true;
        network_flags_ = 0;
        ni_ = 0;
        no_ = 0;
        num_weights_ = 0;
        name_ = string.Empty;
    }

    // network.cpp: Network::Network(NetworkType, const std::string&, int, int).
    protected Network(NetworkType type, string name, int ni, int no)
    {
        type_ = type;
        training_ = TrainingState.TS_ENABLED;
        needs_to_backprop_ = true;
        network_flags_ = 0;
        ni_ = ni;
        no_ = no;
        num_weights_ = 0;
        name_ = name;
    }

    // network.h: type().
    internal NetworkType Type => type_;

    // network.h: IsTraining().
    internal bool IsTraining() => training_ == TrainingState.TS_ENABLED;

    // network.h: needs_to_backprop().
    internal bool NeedsToBackprop => needs_to_backprop_;

    // network.h: num_weights().
    internal int NumWeights => num_weights_;

    // network.h: NumInputs().
    internal int NumInputs() => ni_;

    // network.h: NumOutputs().
    internal int NumOutputs() => no_;

    // network.h: name().
    internal string Name => name_;

    // network.h: network_flags_, read access for the tests and the dumps.
    internal int Flags => network_flags_;

    // network.h: InputShape(). Returns the required shape input to the network.
    internal virtual StaticShape InputShape()
    {
        StaticShape result = new StaticShape();
        return result;
    }

    // network.h: OutputShape(). Returns the shape output from the network given an
    // input shape (which may be partially unknown ie zero).
    internal virtual StaticShape OutputShape(StaticShape input_shape)
    {
        StaticShape result = new StaticShape(input_shape);
        result.depth = no_;
        return result;
    }

    // network.h: spec(). Returns the layer spec string (the VGSL-like form of this layer).
    internal abstract string Spec();

    // network.h: TestFlag(). Returns true if the given flag is set.
    internal bool TestFlag(NetworkFlags flag) => (network_flags_ & (int)flag) != 0;

    // network.h: IsPlumbingType(). Returns true if this is a plumbing type network
    // (one that contains other networks).
    internal virtual bool IsPlumbingType() => false;

    // network.cpp: Network::SetEnableTraining. Suspends/Enables/Permanently disables
    // training by setting the training_ flag. Serialize and DeSerialize only operate on
    // the run-time data if state is TS_DISABLED or TS_TEMP_DISABLE. Specifying
    // TS_TEMP_DISABLE will temporarily disable layers in state TS_ENABLED, allowing a
    // trainer to serialize as if it were a recognizer. TS_RE_ENABLE will re-enable layers
    // that were previously in any disabled state. If in TS_TEMP_DISABLE then the flag is
    // just changed, but if in TS_DISABLED, the deltas in the weight matrices are
    // reinitialized so that a recognizer can be converted back to a trainer.
    internal virtual void SetEnableTraining(TrainingState state)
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
            training_ = state;
        }
    }

    // network.cpp: Network::SetNetworkFlags. Sets flags that control the action of the
    // network. See NetworkFlags enum for bit values.
    internal virtual void SetNetworkFlags(uint flags)
    {
        network_flags_ = (int)flags;
    }

    // network.cpp: Network::SetupNeedsBackprop. Sets needs_to_backprop_ to needs_backprop
    // and returns true if needs_backprop || any weights in this network so the next layer
    // forward can be told to produce backprop for this layer if needed.
    internal virtual bool SetupNeedsBackprop(bool needs_backprop)
    {
        needs_to_backprop_ = needs_backprop;
        return needs_backprop || num_weights_ > 0;
    }

    // network.h: XScaleFactor(). Returns an integer reduction factor that the network
    // applies to the time sequence. Assumes that any 2-d is already eliminated. Used for
    // scaling bounding boxes of truth data.
    internal virtual int XScaleFactor() => 1;

    // network.h: CacheXScaleFactor(). Provides the (minimum) x scale factor to the network
    // (of interest only to input units) so they can determine how to scale bounding boxes.
    internal virtual void CacheXScaleFactor(int factor)
    {
    }

    // network.h: DeSerialize(). Reads from the given file. Returns false in case of error.
    // Should be overridden by subclasses, but NOT called by their DeSerialize.
    internal abstract bool DeSerialize(TFile fp);

    // network.h: Forward(). Runs forward propagation of activations on the input line.
    // Note that input and output are both 2-d arrays.
    // The 1st index is the time element. In a 1-d network, it might be the pixel
    // position on the textline. In a 2-d network, the linearization is defined by
    // the stride_map. (See networkio.h).
    // The 2nd index of input is the network inputs/outputs, and the dimension of
    // the input must match NumInputs() of this network.
    // The output array will be resized as needed so that its 1st dimension is
    // equal to the input, and the 2nd dimension is equal to NumOutputs().
    // The input_transpose is only used by FullyConnected (and so by LSTM) during
    // training. Non-LSTM inference layers are implemented in M1.6; LSTM::Forward
    // remains unimplemented until M1.7.
    internal abstract void Forward(bool debug, NetworkIO input, TransposedArray? input_transpose,
                                   NetworkScratch scratch, NetworkIO output);

    // network.cpp: getNetworkType. Reads the type of the next serialized layer: either
    // the int8 type code, or NT_NONE followed by the name in kTypeNames.
    private static NetworkType getNetworkType(TFile fp)
    {
        if (!fp.DeSerialize(out sbyte data))
        {
            return NetworkType.NT_NONE;
        }
        if (data == (sbyte)NetworkType.NT_NONE)
        {
            if (!fp.DeSerialize(out string type_name))
            {
                return NetworkType.NT_NONE;
            }
            for (data = 0; data < (int)NetworkType.NT_COUNT && type_name != kTypeNames[data]; ++data)
            {
            }
            if (data == (int)NetworkType.NT_COUNT)
            {
                TessLog.TPrintf("Invalid network layer type:" + type_name + "\n");
                return NetworkType.NT_NONE;
            }
        }
        return (NetworkType)data;
    }

    // network.cpp: Network::CreateFromFile. Reads from the given file. Returns null in
    // case of error. Determines the type of the serialized class and calls its
    // DeSerialize on a new object of the appropriate type, which is returned.
    internal static Network? CreateFromFile(TFile fp, KernelSet? kernels = null)
    {
        NetworkType type;       // Type of the derived network class.
        TrainingState training; // Are we currently training?
        bool needs_to_backprop; // This network needs to output back_deltas.
        int network_flags;      // Behavior control flags in NetworkFlags.
        int ni;                 // Number of input values.
        int no;                 // Number of output values.
        int num_weights;        // Number of weights in this and sub-network.
        string name;            // A unique name for this layer.
        sbyte data;
        Network? network = null;
        type = getNetworkType(fp);
        if (!fp.DeSerialize(out data))
        {
            return null;
        }
        training = data == (sbyte)TrainingState.TS_ENABLED ? TrainingState.TS_ENABLED : TrainingState.TS_DISABLED;
        if (!fp.DeSerialize(out data))
        {
            return null;
        }
        needs_to_backprop = data != 0;
        if (!fp.DeSerialize(out network_flags))
        {
            return null;
        }
        if (!fp.DeSerialize(out ni))
        {
            return null;
        }
        if (!fp.DeSerialize(out no))
        {
            return null;
        }
        if (!fp.DeSerialize(out num_weights))
        {
            return null;
        }
        if (!fp.DeSerialize(out name))
        {
            return null;
        }

        if (ni < 0 || no < 0 || num_weights < 0)
        {
            TessLog.TPrintf("Error: invalid network layer parameters: type=" + I((int)type) + " ni=" + I(ni) +
                            " no=" + I(no) + " num_weights=" + I(num_weights) + "\n");
            return null;
        }

        switch (type)
        {
            case NetworkType.NT_CONVOLVE:
                network = new Convolve(name, ni, 0, 0);
                break;
            case NetworkType.NT_DROPOUT:
                network = new Dropout(name, ni, 0.5f);
                break;
            case NetworkType.NT_INPUT:
                network = new Input(name, ni, no);
                break;
            case NetworkType.NT_LSTM:
            case NetworkType.NT_LSTM_SOFTMAX:
            case NetworkType.NT_LSTM_SOFTMAX_ENCODED:
            case NetworkType.NT_LSTM_SUMMARY:
                network = new LSTM(name, ni, no, no, false, type);
                break;
            case NetworkType.NT_MAXPOOL:
                network = new Maxpool(name, ni, 0, 0);
                break;
            // All variants of Parallel.
            case NetworkType.NT_PARALLEL:
            case NetworkType.NT_REPLICATED:
            case NetworkType.NT_PAR_RL_LSTM:
            case NetworkType.NT_PAR_UD_LSTM:
            case NetworkType.NT_PAR_2D_LSTM:
                network = new Parallel(name, type);
                break;
            case NetworkType.NT_RECONFIG:
                network = new Reconfig(name, ni, 0, 0);
                break;
            // All variants of reversed.
            case NetworkType.NT_XREVERSED:
            case NetworkType.NT_YREVERSED:
            case NetworkType.NT_XYTRANSPOSE:
                network = new Reversed(name, type);
                break;
            case NetworkType.NT_SERIES:
                network = new Series(name);
                break;
            case NetworkType.NT_TENSORFLOW:
                TessLog.TPrintf("Unsupported TensorFlow model\n");
                break;
            // All variants of FullyConnected.
            case NetworkType.NT_SOFTMAX:
            case NetworkType.NT_SOFTMAX_NO_CTC:
            case NetworkType.NT_RELU:
            case NetworkType.NT_TANH:
            case NetworkType.NT_LINEAR:
            case NetworkType.NT_LOGISTIC:
            case NetworkType.NT_POSCLIP:
            case NetworkType.NT_SYMCLIP:
                network = new FullyConnected(name, ni, no, type);
                break;
            default:
                break;
        }
        if (network != null)
        {
            network.training_ = training;
            network.needs_to_backprop_ = needs_to_backprop;
            network.network_flags_ = network_flags;
            network.kernels_ = kernels;
            network.num_weights_ = num_weights;
            if (!network.DeSerialize(fp))
            {
                network = null;
            }
        }
        return network;
    }

    // std::to_string(int): the invariant decimal form used by the spec strings.
    internal static string I(int value) => value.ToString(CultureInfo.InvariantCulture);
}
