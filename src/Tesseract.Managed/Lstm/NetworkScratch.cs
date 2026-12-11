// Port of Tesseract 5.5.5 src/lstm/networkscratch.h.
// GradientStore supplies zeroed matrix storage only; its training callers are not ported.
// No training/backward algorithms are included. Leases are stack-local value types;
// do not copy an active lease. Buffers are retained by the per-network scratch owner.
using System;
using System.Collections.Generic;
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

internal sealed class NetworkScratch
{
    internal bool int_mode;

    // The random number generator of the engine that owns this scratch space. Layers that pad with noise (Convolve) use
    // it, so a network that several engines share holds no random state (upstream: Network::SetRandomizer).
    internal TRand? Randomizer;
    private readonly Stack<NetworkIO> int_stack_ = new();
    private readonly Stack<NetworkIO> float_stack_ = new();
    private readonly Stack<Generic2DArray<float>> vec_stack_ = new();
    private readonly Stack<Generic2DArray<float>> array_stack_ = new();

    internal struct IO : IDisposable
    {
        private Stack<NetworkIO>? stack_;
        private NetworkIO? network_io_;
        internal readonly NetworkIO get => network_io_ ?? throw new InvalidOperationException("Resize scratch IO before use.");

        // networkscratch.h: NetworkScratch::IO::IO.
        internal IO(NetworkIO src, NetworkScratch scratch)
        {
            stack_ = scratch.int_mode && src.int_mode ? scratch.int_stack_ : scratch.float_stack_;
            network_io_ = stack_.Borrow();
        }

        // networkscratch.h: NetworkScratch::IO::Resize.
        internal void Resize(NetworkIO src, int num_features, NetworkScratch scratch)
        {
            Init(scratch.int_mode && src.int_mode, scratch);
            get.Resize(src, num_features);
        }

        // networkscratch.h: NetworkScratch::IO::Resize2d.
        internal void Resize2d(bool int_mode, int width, int num_features, NetworkScratch scratch)
        {
            Init(scratch.int_mode && int_mode, scratch);
            get.Resize2d(int_mode, width, num_features);
        }

        // networkscratch.h: NetworkScratch::IO::ResizeFloat.
        internal void ResizeFloat(NetworkIO src, int num_features, NetworkScratch scratch)
        {
            Init(false, scratch);
            get.ResizeFloat(src, num_features);
        }

        // networkscratch.h: IO lazy borrow shared by Resize/Resize2d/ResizeFloat.
        private void Init(bool mode, NetworkScratch scratch)
        {
            if (stack_ == null)
            {
                stack_ = mode ? scratch.int_stack_ : scratch.float_stack_;
                network_io_ = stack_.Borrow();
            }
        }

        // networkscratch.h: NetworkScratch::IO::~IO.
        public void Dispose()
        {
            if (stack_ != null && network_io_ != null)
            {
                stack_.Return(network_io_);
                stack_ = null;
                network_io_ = null;
            }
        }
    }

    internal struct FloatVec : IDisposable
    {
        private NetworkScratch? scratch_space_;
        private Generic2DArray<float>? vec_;
        internal readonly Span<float> get => vec_ == null ? Span<float>.Empty : vec_.Data;

        // networkscratch.h: NetworkScratch::FloatVec::FloatVec.
        internal FloatVec(int size, NetworkScratch scratch)
        {
            scratch_space_ = null;
            vec_ = null;
            Init(size, scratch);
        }

        // networkscratch.h: NetworkScratch::FloatVec::Init.
        internal void Init(int size, NetworkScratch scratch)
        {
            Init(size, size, scratch);
        }

        // networkscratch.h: NetworkScratch::FloatVec::Init(size, reserve, scratch).
        internal void Init(int size, int reserve, NetworkScratch scratch)
        {
            Dispose();
            scratch_space_ = scratch;
            vec_ = scratch.vec_stack_.Borrow();
            vec_.ResizeNoInit(1, reserve);
        }

        // networkscratch.h: NetworkScratch::FloatVec::~FloatVec.
        public void Dispose()
        {
            if (scratch_space_ != null && vec_ != null)
            {
                scratch_space_.vec_stack_.Return(vec_);
                scratch_space_ = null;
                vec_ = null;
            }
        }
    }

    internal struct GradientStore : IDisposable
    {
        private NetworkScratch? scratch_space_;
        private Generic2DArray<float>? array_;
        internal readonly Generic2DArray<float> get => array_ ?? throw new InvalidOperationException("Init gradient store before use.");

        // networkscratch.h: NetworkScratch::GradientStore::Init.
        internal void Init(int size1, int size2, NetworkScratch scratch)
        {
            Dispose();
            scratch_space_ = scratch;
            array_ = scratch.array_stack_.Borrow();
            array_.Resize(size1, size2, 0f);
        }

        // networkscratch.h: NetworkScratch::GradientStore::~GradientStore.
        public void Dispose()
        {
            if (scratch_space_ != null && array_ != null)
            {
                scratch_space_.array_stack_.Return(array_);
                scratch_space_ = null;
                array_ = null;
            }
        }
    }

    // networkscratch.h: NetworkScratch::Stack. Return order need not be LIFO.
    internal sealed class Stack<T> where T : class, new()
    {
        private readonly List<T> stack_ = new();
        private readonly List<bool> flags_ = new();
        private readonly Dictionary<T, int> indices_ = new(ReferenceEqualityComparer.Instance);
        private readonly object mutex_ = new();
        private int stack_top_;

        // networkscratch.h: NetworkScratch::Stack::Borrow.
        internal T Borrow()
        {
            lock (mutex_)
            {
                if (stack_top_ == stack_.Count)
                {
                    T item = new();
                    indices_.Add(item, stack_top_);
                    stack_.Add(item);
                    flags_.Add(false);
                }
                flags_[stack_top_] = true;
                return stack_[stack_top_++];
            }
        }

        // networkscratch.h: NetworkScratch::Stack::Return.
        internal void Return(T item)
        {
            lock (mutex_)
            {
                if (indices_.TryGetValue(item, out int index) && index < stack_top_)
                {
                    flags_[index] = false;
                }
                while (stack_top_ > 0 && !flags_[stack_top_ - 1])
                {
                    --stack_top_;
                }
            }
        }
    }
}
