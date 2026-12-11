// Port of Tesseract 5.5.5 src/lstm/plumbing.h and src/lstm/plumbing.cpp (M1.5: the graph
// without the forward pass).
//
// Ported: the constructor, InputShape, IsPlumbingType, SetEnableTraining, SetNetworkFlags,
// SetRandomizer, AddToStack, SetupNeedsBackprop, XScaleFactor, CacheXScaleFactor,
// EnumerateLayers, GetLayer, LayerLearningRate, DeSerialize (with the dimension checks
// of the children and the layer-specific learning rates), and the stack accessor.
//
// Not ported:
// - Training: InitWeights, RemapOutputs, ConvertToInt, ScaleLayerLearningRate,
//   SetLayerLearningRate, LayerLearningRatePtr as a writable pointer, Update,
//   CountAlternators, Backward. The learning_rates_ vector is still read from the file
//   (its presence depends on NF_LAYER_SPECIFIC_LR) so the stream position equals upstream.
// - Serialize, DebugWeights.
// - Forward: throws until M1.6; Series, Parallel and Reversed override it.
using System;
using System.Collections.Generic;
using System.Globalization;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

/// <summary>plumbing.h: Plumbing. Base class of the networks that contain other networks.</summary>
internal abstract class Plumbing : Network
{
    // plumbing.h: stack_. The networks.
    protected readonly List<Network> stack_ = new List<Network>();

    // plumbing.h: learning_rates_. Layer-specific learning rates (one per child), present
    // iff NF_LAYER_SPECIFIC_LR is set.
    protected float[] learning_rates_ = Array.Empty<float>();

    // plumbing.cpp: Plumbing::Plumbing. ni_ and no_ will be set by AddToStack.
    protected Plumbing(string name)
        : base(NetworkType.NT_PARALLEL, name, 0, 0)
    {
    }

    // plumbing.h: InputShape(). Returns the required shape input to the network.
    internal override StaticShape InputShape() => stack_[0].InputShape();

    // plumbing.h: IsPlumbingType(). Returns true if this is a plumbing type network
    // (one that contains other networks).
    internal override bool IsPlumbingType() => true;

    // plumbing.h: stack_, read access for the walkers (the tests and the dumps).
    internal IReadOnlyList<Network> Stack => stack_;

    // plumbing.h: learning_rates_, read access for the tests.
    internal ReadOnlySpan<float> LearningRates => learning_rates_;

    // plumbing.cpp: Plumbing::SetEnableTraining. Suspends/Enables training by setting the
    // training_ flag. Serialize and DeSerialize only operate on the run-time data if state
    // is false.
    internal override void SetEnableTraining(TrainingState state)
    {
        base.SetEnableTraining(state);
        foreach (Network i in stack_)
        {
            i.SetEnableTraining(state);
        }
    }

    // plumbing.cpp: Plumbing::SetNetworkFlags. Sets flags that control the action of the
    // network. See NetworkFlags enum for bit values.
    internal override void SetNetworkFlags(uint flags)
    {
        base.SetNetworkFlags(flags);
        foreach (Network i in stack_)
        {
            i.SetNetworkFlags(flags);
        }
    }

    // plumbing.cpp: Plumbing::AddToStack. Adds the given network to the stack.
    internal virtual void AddToStack(Network network)
    {
        if (stack_.Count == 0)
        {
            ni_ = network.NumInputs();
            no_ = network.NumOutputs();
        }
        else if (type_ == NetworkType.NT_SERIES)
        {
            // ni is input of first, no output of last, others match output to input.
            if (no_ != network.NumInputs())
            {
                throw new TessErrorException("ASSERT_HOST(no_ == network->NumInputs()) in Plumbing::AddToStack");
            }
            no_ = network.NumOutputs();
        }
        else
        {
            // All parallel types. Output is sum of outputs, inputs all match.
            if (ni_ != network.NumInputs())
            {
                throw new TessErrorException("ASSERT_HOST(ni_ == network->NumInputs()) in Plumbing::AddToStack");
            }
            no_ += network.NumOutputs();
        }
        stack_.Add(network);
    }

    // plumbing.cpp: Plumbing::SetupNeedsBackprop. Sets needs_to_backprop_ to
    // needs_backprop and calls on sub-network according to needs_backprop || any weights
    // in this network.
    internal override bool SetupNeedsBackprop(bool needs_backprop)
    {
        if (IsTraining())
        {
            needs_to_backprop_ = needs_backprop;
            bool retval = needs_backprop;
            foreach (Network i in stack_)
            {
                if (i.SetupNeedsBackprop(needs_backprop))
                {
                    retval = true;
                }
            }
            return retval;
        }
        // Frozen networks don't do backprop.
        needs_to_backprop_ = false;
        return false;
    }

    // plumbing.cpp: Plumbing::XScaleFactor. Returns an integer reduction factor that the
    // network applies to the time sequence. Assumes that any 2-d is already eliminated.
    // Used for scaling bounding boxes of truth data.
    internal override int XScaleFactor()
    {
        return stack_[0].XScaleFactor();
    }

    // plumbing.cpp: Plumbing::CacheXScaleFactor. Provides the (minimum) x scale factor to
    // the network (of interest only to input units) so they can determine how to scale
    // bounding boxes.
    internal override void CacheXScaleFactor(int factor)
    {
        foreach (Network i in stack_)
        {
            i.CacheXScaleFactor(factor);
        }
    }

    // plumbing.cpp: Plumbing::EnumerateLayers. Returns a set of strings representing the
    // layer-ids of all layers below.
    internal void EnumerateLayers(string? prefix, List<string> layers)
    {
        for (int i = 0; i < stack_.Count; ++i)
        {
            string layer_name = string.Empty;
            if (prefix != null)
            {
                layer_name = prefix;
            }
            layer_name += ":" + i.ToString(CultureInfo.InvariantCulture);
            if (stack_[i].IsPlumbingType())
            {
                Plumbing plumbing = (Plumbing)stack_[i];
                plumbing.EnumerateLayers(layer_name, layers);
            }
            else
            {
                layers.Add(layer_name);
            }
        }
    }

    // plumbing.cpp: Plumbing::GetLayer. Returns a pointer to the network layer
    // corresponding to the given id.
    internal Network? GetLayer(string id)
    {
        int index = ParseLeadingInt(id, out string next_id);
        if (index < 0 || index >= stack_.Count)
        {
            return null;
        }
        if (stack_[index].IsPlumbingType())
        {
            Plumbing plumbing = (Plumbing)stack_[index];
            if (next_id.Length == 0 || next_id[0] != ':')
            {
                throw new TessErrorException("ASSERT_HOST(*next_id == ':') in Plumbing::GetLayer");
            }
            return plumbing.GetLayer(next_id.Substring(1));
        }
        return stack_[index];
    }

    // plumbing.h: LayerLearningRate. Returns the learning rate for a specific layer of
    // the stack. Upstream returns *LayerLearningRatePtr(id) and so aborts on a null
    // pointer; the port throws for an id that has no learning rate.
    internal float LayerLearningRate(string id)
    {
        float? rate = LayerLearningRateValue(id);
        if (rate == null)
        {
            throw new TessErrorException("Plumbing::LayerLearningRate: no learning rate for layer " + id);
        }
        return rate.Value;
    }

    // plumbing.cpp: Plumbing::LayerLearningRatePtr, as a value. Returns the learning rate
    // for the given layer id, or null if the id or the rate does not exist.
    private float? LayerLearningRateValue(string id)
    {
        int index = ParseLeadingInt(id, out string next_id);
        if (index < 0 || index >= stack_.Count)
        {
            return null;
        }
        if (stack_[index].IsPlumbingType())
        {
            Plumbing plumbing = (Plumbing)stack_[index];
            if (next_id.Length == 0 || next_id[0] != ':')
            {
                throw new TessErrorException("ASSERT_HOST(*next_id == ':') in Plumbing::LayerLearningRatePtr");
            }
            return plumbing.LayerLearningRateValue(next_id.Substring(1));
        }
        if (index >= learning_rates_.Length)
        {
            return null;
        }
        return learning_rates_[index];
    }

    // cstdlib: strtol(id, &next_id, 10) as used by GetLayer and LayerLearningRatePtr:
    // optional leading whitespace and sign, then decimal digits; the rest of the string
    // is returned in rest. Without digits the value is 0 and rest is the whole id.
    private static int ParseLeadingInt(string id, out string rest)
    {
        int pos = 0;
        while (pos < id.Length && char.IsWhiteSpace(id[pos]))
        {
            pos++;
        }
        bool negative = false;
        if (pos < id.Length && (id[pos] == '+' || id[pos] == '-'))
        {
            negative = id[pos] == '-';
            pos++;
        }
        int digits = pos;
        long value = 0;
        while (pos < id.Length && id[pos] >= '0' && id[pos] <= '9')
        {
            if (value < int.MaxValue)
            {
                value = value * 10 + (id[pos] - '0');
            }
            pos++;
        }
        if (pos == digits)
        {
            rest = id;
            return 0;
        }
        if (value > int.MaxValue)
        {
            value = int.MaxValue;
        }
        rest = id.Substring(pos);
        return negative ? (int)-value : (int)value;
    }

    // plumbing.cpp: Plumbing::DeSerialize. Reads from the given file. Returns false in
    // case of error.
    internal override bool DeSerialize(TFile fp)
    {
        stack_.Clear();
        no_ = 0; // We will be modifying this as we AddToStack.
        if (!fp.DeSerialize(out uint size))
        {
            return false;
        }
        // Reject unreasonably large network stacks.
        if (size > 10000)
        {
            return false;
        }
        // Reject empty stacks: XScaleFactor, CacheXScaleFactor and other methods
        // unconditionally dereference stack_[0] during network initialization.
        // A Series needs at least two networks (see Series::Forward).
        if (size == 0 || (Type == NetworkType.NT_SERIES && size == 1))
        {
            return false;
        }
        for (uint i = 0; i < size; ++i)
        {
            Network? network = CreateFromFile(fp, kernels_);
            if (network == null)
            {
                return false;
            }
            // Validate the dimensions before AddToStack combines the child layers.
            if (stack_.Count != 0 &&
                ((type_ == NetworkType.NT_SERIES && no_ != network.NumInputs()) ||
                 (type_ != NetworkType.NT_SERIES &&
                  (ni_ != network.NumInputs() ||
                   network.NumOutputs() > int.MaxValue - no_))))
            {
                return false;
            }
            AddToStack(network);
        }
        if (TestFlag(NetworkFlags.NF_LAYER_SPECIFIC_LR) && !fp.DeSerialize(out learning_rates_))
        {
            return false;
        }
        return true;
    }
}
