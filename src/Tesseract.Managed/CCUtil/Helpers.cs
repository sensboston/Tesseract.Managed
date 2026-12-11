// Port of Tesseract 5.5.5 src/ccutil/helpers.h.
// Legacy-only helpers omitted: serialization templates, IntersectRange and RoundUp.
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Tesseract.CCUtil;

/// <summary>Common helpers used by the LSTM build.</summary>
internal static class Helpers
{
    // helpers.h: copy_string.
    public static string copy_string(string value) => new string(value.AsSpan());

    // helpers.h: contains.
    public static bool contains<T>(IEnumerable<T> values, T value)
    {
        foreach (T item in values)
        {
            if (EqualityComparer<T>.Default.Equals(item, value))
            {
                return true;
            }
        }
        return false;
    }

    // helpers.h: split.
    public static IReadOnlyList<string> split(string value, char separator)
    {
        var result = new List<string>();
        int start = 0;
        for (int i = 0; i < value.Length; ++i)
        {
            if (value[i] == separator)
            {
                if (i > start)
                {
                    result.Add(value.Substring(start, i - start));
                }
                start = i + 1;
            }
        }
        if (start < value.Length)
        {
            result.Add(value.Substring(start));
        }
        return result;
    }

    // helpers.h: ClipToRange.
    public static T ClipToRange<T>(T x, T lowerBound, T upperBound) where T : IComparable<T>
    {
        if (x.CompareTo(lowerBound) < 0)
        {
            return lowerBound;
        }
        if (x.CompareTo(upperBound) > 0)
        {
            return upperBound;
        }
        return x;
    }

    // helpers.h: UpdateRange(x, lower_bound, upper_bound).
    public static void UpdateRange<T>(T x, ref T lowerBound, ref T upperBound) where T : IComparable<T>
    {
        if (x.CompareTo(lowerBound) < 0)
        {
            lowerBound = x;
        }
        if (x.CompareTo(upperBound) > 0)
        {
            upperBound = x;
        }
    }

    // helpers.h: UpdateRange(x_lo, x_hi, lower_bound, upper_bound).
    public static void UpdateRange<T>(T xLow, T xHigh, ref T lowerBound, ref T upperBound) where T : IComparable<T>
    {
        if (xLow.CompareTo(lowerBound) < 0)
        {
            lowerBound = xLow;
        }
        if (xHigh.CompareTo(upperBound) > 0)
        {
            upperBound = xHigh;
        }
    }

    // helpers.h: Modulo.
    public static int Modulo(int a, int b) => (a % b + b) % b;

    // helpers.h: DivRounded.
    public static int DivRounded(int a, int b)
    {
        if (b < 0)
        {
            return -DivRounded(a, -b);
        }
        return a >= 0 ? (a + b / 2) / b : (a - b / 2) / b;
    }

    // helpers.h: IntCastRounded(double).
    public static int IntCastRounded(double x)
    {
        Debug.Assert(double.IsFinite(x));
        Debug.Assert(x < int.MaxValue);
        Debug.Assert(x > int.MinValue);
        return x >= 0.0 ? (int)(x + 0.5) : -(int)(-x + 0.5);
    }

    // helpers.h: IntCastRounded(float).
    public static int IntCastRounded(float x)
    {
        Debug.Assert(float.IsFinite(x));
        return x >= 0.0f ? (int)(x + 0.5f) : -(int)(-x + 0.5f);
    }

    // helpers.h: ReverseN.
    public static void ReverseN(Span<byte> data)
    {
        Debug.Assert(data.Length == 1 || data.Length == 2 || data.Length == 4 || data.Length == 8);
        data.Reverse();
    }

    // helpers.h: Reverse16.
    public static ushort Reverse16(ushort value) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);

    // helpers.h: Reverse16, span-based managed equivalent.
    public static void Reverse16(Span<byte> data) => ReverseN(data);

    // helpers.h: Reverse32.
    public static uint Reverse32(uint value) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);

    // helpers.h: Reverse32, span-based managed equivalent.
    public static void Reverse32(Span<byte> data) => ReverseN(data);

    // helpers.h: chomp_string.
    public static string chomp_string(string value) => value.TrimEnd('\n', '\r');

    // helpers.h: chomp_string.
    public static void chomp_string(char[] value)
    {
        int end = Array.IndexOf(value, '\0');
        if (end < 0)
        {
            end = value.Length;
        }
        while (end > 0 && (value[end - 1] == '\n' || value[end - 1] == '\r'))
        {
            value[--end] = '\0';
        }
    }
}

// Port of Tesseract 5.5.5 helpers.h: TRand.
internal sealed class TRand
{
    private ulong seed = 1;

    // helpers.h: TRand::set_seed.
    public void set_seed(ulong value) => seed = value;

    // helpers.h: TRand::IntRand.
    public int IntRand()
    {
        Iterate();
        return (int)(seed >> 33);
    }

    // helpers.h: TRand::SignedRand.
    public double SignedRand(double range) => range * 2.0 * IntRand() / int.MaxValue - range;

    // helpers.h: TRand::UnsignedRand.
    public double UnsignedRand(double range) => range * IntRand() / int.MaxValue;

    // helpers.h: TRand::Iterate.
    private void Iterate() => seed = unchecked(seed * 6364136223846793005UL + 1442695040888963407UL);
}
