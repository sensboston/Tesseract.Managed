// Port of Tesseract 5.5.5 src/arch/intsimdmatrix.h and src/arch/intsimdmatrix.cpp.
// The shaped weight layout and the kernels follow the design of
// intsimdmatrixavx2.cpp, intsimdmatrixneon.cpp and intsimdmatrixsse.cpp (groups
// of 4 inputs, outputs in registers, bias after the weights of a register set),
// but they are written with System.Runtime.Intrinsics, see IntSimdKernels.cs.
//
// Differences from upstream:
// - The kernels need no padding of the input and of the output vectors: the
//   tail of the inputs and the partial last register set are handled inside the
//   kernel. So num_outputs_per_register and num_inputs_per_register are 1 and
//   RoundInputs and RoundOutputs are the identity. The layout parameters are in
//   shape_lanes and shape_registers.
// - There is one kernel per instruction set, picked by name (Name).
// - The RVV variant is not ported. The SSE variant is SseKernel (shape 1, 1, 1, 1 as upstream), name sse41; Ssse3Kernel is the 128 bit version of the AVX2 kernel;
//   the portable Vector128 kernel is the fallback for CPUs without SSE4.1.
// For the generic path intSimdMatrix is null.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Tesseract.Arch;

/// <summary>Generic int8 matrix times vector with float scales.</summary>
internal sealed class IntSimdMatrix
{
    // intsimdmatrix.h: MatrixDotVectorFunction.
    internal delegate void MatrixDotVectorFunction(int dim1, int dim2, ReadOnlySpan<sbyte> wi, ReadOnlySpan<float> scales, ReadOnlySpan<sbyte> u, Span<float> v);

    // intsimdmatrix.h: matrixDotVectorFunction.
    internal MatrixDotVectorFunction? matrixDotVectorFunction;

    // intsimdmatrix.h: num_outputs_per_register_.
    internal int num_outputs_per_register;

    // intsimdmatrix.h: max_output_registers_.
    internal int max_output_registers;

    // intsimdmatrix.h: num_inputs_per_register_.
    internal int num_inputs_per_register;

    // intsimdmatrix.h: num_inputs_per_group_.
    internal int num_inputs_per_group;

    // Name of the kernel, for diagnostics and for the override by name.
    internal string name = "generic";

    // Number of 32 bit outputs in one hardware register. The shaped weights are
    // padded to a multiple of this. 0 for a matrix without a layout.
    internal int shape_lanes;

    // Number of registers that make a block of outputs (the rest is done one register at a time).
    internal int shape_registers = 4;

    // Name of the environment variable that overrides the default selection.
    internal const string OverrideVariable = "TESSERACT_MANAGED_INTSIMD";

    // intsimdmatrix.h: intSimdMatrix. Null means the generic path. By default the best
    // kernel of this machine, or the one named in the environment variable
    // TESSERACT_MANAGED_INTSIMD ("generic" or a kernel name).
    internal static IntSimdMatrix? intSimdMatrix;

    // Built once, thread safely (several engines may select kernels at the same time).
    private static readonly Lazy<IReadOnlyList<IntSimdMatrix>> available = new Lazy<IReadOnlyList<IntSimdMatrix>>(BuildAvailable);

    static IntSimdMatrix()
    {
        intSimdMatrix = SelectBest();
    }

    // intsimdmatrix.h: IntSimdMatrix.
    internal IntSimdMatrix(MatrixDotVectorFunction? func, int numOutputsPerRegister, int maxOutputRegisters, int numInputsPerRegister, int numInputsPerGroup)
    {
        matrixDotVectorFunction = func;
        num_outputs_per_register = numOutputsPerRegister;
        max_output_registers = maxOutputRegisters;
        num_inputs_per_register = numInputsPerRegister;
        num_inputs_per_group = numInputsPerGroup;
    }

    private static IntSimdMatrix MakeKernel(string name, int lanes, MatrixDotVectorFunction func)
    {
        IntSimdMatrix m = new IntSimdMatrix(func, 1, 4, 1, 4);
        m.name = name;
        m.shape_lanes = lanes;
        m.shape_registers = 4;
        return m;
    }

    // All kernels that run on this machine, the portable one first, the best one last.
    internal static IReadOnlyList<IntSimdMatrix> AvailableKernels => available.Value;

    private static IReadOnlyList<IntSimdMatrix> BuildAvailable()
    {
        {
            {
                List<IntSimdMatrix> list = new List<IntSimdMatrix>();
                list.Add(MakeKernel("portable", PortableKernel.LanesCount, IntSimdKernels.Run<PortableKernel>));
                if (AdvSimd.Arm64.IsSupported)
                {
                    list.Add(MakeKernel("advsimd", AdvSimdKernel.LanesCount, IntSimdKernels.Run<AdvSimdKernel>));
                }
                if (Dp.IsSupported && AdvSimd.IsSupported)
                {
                    list.Add(MakeKernel("dotprod", DotProdKernel.LanesCount, IntSimdKernels.Run<DotProdKernel>));
                }
                if (Sse41.IsSupported && Ssse3.IsSupported)
                {
                    // Upstream's intSimdMatrixSSE: one output per register, one register.
                    IntSimdMatrix sse = MakeKernel("sse41", SseKernel.LanesCount, SseKernel.Run);
                    sse.shape_registers = 1;
                    sse.num_inputs_per_group = 1;
                    sse.max_output_registers = 1;
                    list.Add(sse);
                }
                if (Ssse3.IsSupported)
                {
                    list.Add(MakeKernel("ssse3", Ssse3Kernel.LanesCount, IntSimdKernels.Run<Ssse3Kernel>));
                }
                if (Avx2.IsSupported)
                {
                    list.Add(MakeKernel("avx2", Avx2Kernel.LanesCount, IntSimdKernels.Run<Avx2Kernel>));
                }
                if (Vector512.IsHardwareAccelerated && Avx512BW.IsSupported)
                {
                    list.Add(MakeKernel("avx512bw", Avx512Kernel.LanesCount, IntSimdKernels.Run<Avx512Kernel>));
                }
#if NET10_0_OR_GREATER
                // AvxVnni is a preview API on .NET 8, so the kernel is built for .NET 10 only.
                if (AvxVnni.IsSupported && Avx2.IsSupported)
                {
                    list.Add(MakeKernel("avxvnni", AvxVnniKernel.LanesCount, IntSimdKernels.Run<AvxVnniKernel>));
                }
#endif
                return list;
            }
        }
    }

    // Finds an available kernel by name; null for "generic" and for unknown or unavailable names.
    internal static IntSimdMatrix? FindKernel(string kernelName)
    {
        foreach (IntSimdMatrix m in AvailableKernels)
        {
            if (m.name == kernelName)
            {
                return m;
            }
        }
        return null;
    }

    // Picks the kernel for this machine. Order of preference: AVX-VNNI (.NET 10),
    // AVX2 on x64 (AVX512BW alone is never the default: AVX2 is as fast and does not
    // risk a lower clock), the ARM64 dot product, AdvSimd, SSSE3 (x64 without AVX2: upstream uses its SSE kernel there, but any
    // kernel with the same integer sums gives the same result), SSE4.1 (upstream design), then the portable Vector128 kernel.
    internal static IntSimdMatrix? SelectBest()
    {
        string? requested = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrEmpty(requested))
        {
            if (requested == "generic")
            {
                return null;
            }
            IntSimdMatrix? forced = FindKernel(requested);
            if (forced != null)
            {
                return forced;
            }
        }
        string[] order = { "avxvnni", "avx2", "dotprod", "advsimd", "ssse3", "sse41" };
        foreach (string n in order)
        {
            IntSimdMatrix? m = FindKernel(n);
            if (m != null)
            {
                return m;
            }
        }
        return FindKernel("portable");
    }

    // intsimdmatrix.cpp: IntSimdMatrix::Init. Computes a reshaped copy of the weight matrix w
    // (dim1 rows of dim2 values, the last one is the bias). Layout: the outputs are padded to
    // a multiple of shape_lanes and cut into sets, first sets of shape_registers * shape_lanes
    // outputs, then sets of shape_lanes outputs. A set holds, for each group of 4 inputs, 4
    // weights of every output of the set, then the biases of the set. Missing values are 0.
    internal sbyte[] Init(ReadOnlySpan<sbyte> w, int dim1, int dim2)
    {
        int numOut = dim1;
        int numIn = dim2 - 1;
        int groups = (numIn + 3) / 4;
        int paddedOut = Roundup(numOut, shape_lanes);
        sbyte[] shaped = new sbyte[paddedOut * (4 * groups + 1)];
        int shapedIndex = 0;
        int output = 0;
        while (output < paddedOut)
        {
            int setSize = shape_lanes * shape_registers;
            if (output + setSize > paddedOut)
            {
                setSize = shape_lanes;
            }
            for (int g = 0; g < groups; ++g)
            {
                for (int j = 0; j < setSize; ++j)
                {
                    for (int i = 0; i < 4; ++i)
                    {
                        int input = g * 4 + i;
                        sbyte weight = 0;
                        if (output + j < numOut && input < numIn)
                        {
                            weight = w[(output + j) * dim2 + input];
                        }
                        shaped[shapedIndex++] = weight;
                    }
                }
            }
            for (int j = 0; j < setSize; ++j)
            {
                sbyte weight = 0;
                if (output + j < numOut)
                {
                    weight = w[(output + j) * dim2 + numIn];
                }
                shaped[shapedIndex++] = weight;
            }
            output += setSize;
        }
        Debug.Assert(shapedIndex == shaped.Length);
        return shaped;
    }

    // intsimdmatrix.h: RoundInputs.
    internal int RoundInputs(int size)
    {
        return Roundup(size, num_inputs_per_register);
    }

    // intsimdmatrix.h: RoundOutputs.
    internal int RoundOutputs(int size)
    {
        return Roundup(size, num_outputs_per_register);
    }

    // intsimdmatrix.h: Roundup.
    internal static int Roundup(int input, int factor)
    {
        return (input + factor - 1) / factor * factor;
    }

    // intsimdmatrix.cpp: IntSimdMatrix::MatrixDotVector.
    internal static void MatrixDotVector(ReadOnlySpan<sbyte> w, ReadOnlySpan<float> scales, ReadOnlySpan<sbyte> u, Span<float> v)
    {
        int numOut = v.Length;
        int numIn = u.Length;
        int stride = numIn + 1;
        Debug.Assert(w.Length == numOut * stride);
        Debug.Assert(scales.Length >= numOut);
        int i = 0;
        for (; i < (numOut / 4) * 4; i += 4)
        {
            ReadOnlySpan<sbyte> wi0 = w.Slice((i + 0) * stride, stride);
            ReadOnlySpan<sbyte> wi1 = w.Slice((i + 1) * stride, stride);
            ReadOnlySpan<sbyte> wi2 = w.Slice((i + 2) * stride, stride);
            ReadOnlySpan<sbyte> wi3 = w.Slice((i + 3) * stride, stride);
            int total0 = 0;
            int total1 = 0;
            int total2 = 0;
            int total3 = 0;
            for (int j = 0; j < numIn; ++j)
            {
                total0 += wi0[j] * u[j];
                total1 += wi1[j] * u[j];
                total2 += wi2[j] * u[j];
                total3 += wi3[j] * u[j];
            }
            v[i + 0] = (total0 + wi0[numIn] * 127) * scales[i + 0];
            v[i + 1] = (total1 + wi1[numIn] * 127) * scales[i + 1];
            v[i + 2] = (total2 + wi2[numIn] * 127) * scales[i + 2];
            v[i + 3] = (total3 + wi3[numIn] * 127) * scales[i + 3];
        }
        for (; i < numOut; ++i)
        {
            ReadOnlySpan<sbyte> wi = w.Slice(i * stride, stride);
            int total = 0;
            for (int j = 0; j < numIn; ++j)
            {
                total += wi[j] * u[j];
            }
            v[i] = (total + wi[numIn] * 127) * scales[i];
        }
    }
}
