// Port of the CHAR_FRAGMENT class from Tesseract 5.5.5
// src/ccutil/unicharset.h and src/ccutil/unicharset.cpp. A fragment string
// has the form |m|1|2 (chunk 1 of 2 of character m), or |m|1n2 when no
// chopping was needed. Representations are UTF-8 bytes here, as upstream.

using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>A fragment of a character, from unicharset.h.</summary>
internal sealed class CHAR_FRAGMENT
{
    // unicharset.h: CHAR_FRAGMENT::kMinLen.
    internal const int kMinLen = 6;

    // unicharset.h: CHAR_FRAGMENT::kMaxLen.
    internal const int kMaxLen = 3 + UNICHAR.UNICHAR_LEN + 2;

    // unicharset.h: CHAR_FRAGMENT::kMaxChunks.
    internal const int kMaxChunks = 5;

    // unicharset.cpp: kSeparator and kNaturalFlag.
    private const byte kSeparator = (byte)'|';
    private const byte kNaturalFlag = (byte)'n';

    private byte[] unichar = Array.Empty<byte>();
    private bool natural;
    private short pos;
    private short total;

    /// <summary>Default fragment: empty unichar, position and total zero.</summary>
    public CHAR_FRAGMENT()
    {
    }

    // unicharset.h: CHAR_FRAGMENT::set_all.
    public void set_all(ReadOnlySpan<byte> unicharValue, int posValue, int totalValue, bool naturalValue)
    {
        set_unichar(unicharValue);
        set_pos(posValue);
        set_total(totalValue);
        set_natural(naturalValue);
    }

    // unicharset.h: CHAR_FRAGMENT::set_unichar. Copies at most UNICHAR_LEN
    // bytes of the C string, as the fixed buffer upstream does.
    public void set_unichar(ReadOnlySpan<byte> value)
    {
        var length = 0;
        while (length < value.Length && length < UNICHAR.UNICHAR_LEN && value[length] != 0)
        {
            length++;
        }
        unichar = value.Slice(0, length).ToArray();
    }

    // Managed convenience for set_unichar above.
    public void set_unichar(string value)
    {
        set_unichar(Encoding.UTF8.GetBytes(value ?? string.Empty).AsSpan());
    }

    // unicharset.h: CHAR_FRAGMENT::set_pos.
    public void set_pos(int value)
    {
        pos = unchecked((short)value);
    }

    // unicharset.h: CHAR_FRAGMENT::set_total.
    public void set_total(int value)
    {
        total = unchecked((short)value);
    }

    // unicharset.h: CHAR_FRAGMENT::get_unichar.
    public byte[] get_unichar()
    {
        return (byte[])unichar.Clone();
    }

    // unicharset.h: CHAR_FRAGMENT::get_pos.
    public int get_pos()
    {
        return pos;
    }

    // unicharset.h: CHAR_FRAGMENT::get_total.
    public int get_total()
    {
        return total;
    }

    // unicharset.cpp: CHAR_FRAGMENT::to_string(const char*, int, int, bool).
    public static byte[] to_string(ReadOnlySpan<byte> unicharValue, int posValue, int totalValue, bool naturalValue)
    {
        var unicharLength = 0;
        while (unicharLength < unicharValue.Length && unicharValue[unicharLength] != 0)
        {
            unicharLength++;
        }
        if (totalValue == 1)
        {
            return unicharValue.Slice(0, unicharLength).ToArray();
        }
        var result = new byte[1 + unicharLength];
        result[0] = kSeparator;
        unicharValue.Slice(0, unicharLength).CopyTo(result.AsSpan(1));
        var suffix = "|" + posValue.ToString(CultureInfo.InvariantCulture) + (naturalValue ? "n" : "|") + totalValue.ToString(CultureInfo.InvariantCulture);
        if (suffix.Length > kMaxLen - 1)
        {
            suffix = suffix.Substring(0, kMaxLen - 1);
        }
        var suffixBytes = Encoding.ASCII.GetBytes(suffix);
        var output = new byte[result.Length + suffixBytes.Length];
        result.CopyTo(output, 0);
        suffixBytes.CopyTo(output, result.Length);
        return output;
    }

    // unicharset.h: CHAR_FRAGMENT::to_string.
    public byte[] to_string()
    {
        return to_string(unichar.AsSpan(), pos, total, natural);
    }

    // unicharset.h: CHAR_FRAGMENT::equals.
    public bool equals(ReadOnlySpan<byte> otherUnichar, int otherPos, int otherTotal)
    {
        var otherLength = 0;
        while (otherLength < otherUnichar.Length && otherUnichar[otherLength] != 0)
        {
            otherLength++;
        }
        if (unichar.Length != otherLength)
        {
            return false;
        }
        if (!unichar.AsSpan().SequenceEqual(otherUnichar.Slice(0, otherLength)))
        {
            return false;
        }
        return pos == otherPos && total == otherTotal;
    }

    // unicharset.h: CHAR_FRAGMENT::equals(const CHAR_FRAGMENT*).
    public bool equals(CHAR_FRAGMENT? other)
    {
        if (other == null)
        {
            return false;
        }
        return equals(other.unichar.AsSpan(), other.pos, other.total);
    }

    // unicharset.h: CHAR_FRAGMENT::is_continuation_of.
    public bool is_continuation_of(CHAR_FRAGMENT? fragment)
    {
        Debug.Assert(fragment != null);
        if (fragment == null)
        {
            return false;
        }
        if (!unichar.AsSpan().SequenceEqual(fragment.unichar.AsSpan()))
        {
            return false;
        }
        return total == fragment.total && pos == fragment.pos + 1;
    }

    // unicharset.h: CHAR_FRAGMENT::is_beginning.
    public bool is_beginning()
    {
        return pos == 0;
    }

    // unicharset.h: CHAR_FRAGMENT::is_ending.
    public bool is_ending()
    {
        return pos == total - 1;
    }

    // unicharset.h: CHAR_FRAGMENT::is_natural.
    public bool is_natural()
    {
        return natural;
    }

    // unicharset.h: CHAR_FRAGMENT::set_natural.
    public void set_natural(bool value)
    {
        natural = value;
    }

    // unicharset.cpp: CHAR_FRAGMENT::parse_from_string. Returns null when
    // the string does not represent a fragment. An illegal UTF-8 byte in
    // the unichar part returns null here; upstream steps by zero there and
    // never returns, so there is no upstream result to match.
    public static CHAR_FRAGMENT? parse_from_string(ReadOnlySpan<byte> str)
    {
        var len = 0;
        while (len < str.Length && str[len] != 0)
        {
            len++;
        }
        if (len < kMinLen || str[0] != kSeparator)
        {
            return null;
        }
        var ptr = 1;
        var step = 0;
        while (ptr + step < len && str[ptr + step] != kSeparator)
        {
            var byteStep = UNICHAR.utf8_step_at(str, ptr + step);
            if (byteStep == 0)
            {
                return null;
            }
            step += byteStep;
        }
        if (step == 0 || step > UNICHAR.UNICHAR_LEN)
        {
            return null;
        }
        // upstream: a multi-byte character cut off by the end of the string is read past the terminator of the string.
        if (ptr + step > len)
        {
            return null;
        }
        var unicharValue = str.Slice(ptr, step).ToArray();
        ptr += step;
        var posValue = 0;
        var totalValue = 0;
        var naturalValue = false;
        for (var i = 0; i < 2; i++)
        {
            var current = ptr < len ? str[ptr] : (byte)0;
            if (ptr > len || current != kSeparator)
            {
                if (i == 1 && current == kNaturalFlag)
                {
                    naturalValue = true;
                }
                else
                {
                    return null;
                }
            }
            ptr++;
            var parsed = Strtol(str, ptr, len, out var endIndex);
            if (i == 0)
            {
                posValue = unchecked((int)parsed);
            }
            else
            {
                totalValue = unchecked((int)parsed);
            }
            ptr = endIndex;
        }
        if (ptr != len)
        {
            return null;
        }
        var fragment = new CHAR_FRAGMENT();
        fragment.set_all(unicharValue.AsSpan(), posValue, totalValue, naturalValue);
        return fragment;
    }

    // Managed convenience for parse_from_string above.
    public static CHAR_FRAGMENT? parse_from_string(string str)
    {
        return parse_from_string(Encoding.UTF8.GetBytes(str ?? string.Empty).AsSpan());
    }

    // strtol from unicharset.cpp parse_from_string, base 10, on a byte span.
    private static long Strtol(ReadOnlySpan<byte> str, int start, int len, out int endIndex)
    {
        var p = start;
        while (p < len && IsSpace(str[p]))
        {
            p++;
        }
        var negative = false;
        if (p < len && (str[p] == (byte)'+' || str[p] == (byte)'-'))
        {
            negative = str[p] == (byte)'-';
            p++;
        }
        var digitStart = p;
        ulong magnitude = 0;
        var overflow = false;
        while (p < len && str[p] >= (byte)'0' && str[p] <= (byte)'9')
        {
            if (!overflow)
            {
                magnitude = magnitude * 10 + (ulong)(str[p] - (byte)'0');
                if (magnitude > 9223372036854775808UL)
                {
                    overflow = true;
                }
            }
            p++;
        }
        if (p == digitStart)
        {
            endIndex = start;
            return 0;
        }
        endIndex = p;
        if (overflow)
        {
            return negative ? long.MinValue : long.MaxValue;
        }
        if (negative)
        {
            if (magnitude == 9223372036854775808UL)
            {
                return long.MinValue;
            }
            return -(long)magnitude;
        }
        if (magnitude > (ulong)long.MaxValue)
        {
            return long.MaxValue;
        }
        return (long)magnitude;
    }

    // Whitespace test for strtol in the classic locale.
    private static bool IsSpace(byte value)
    {
        return value == (byte)' ' || value == (byte)'\t' || value == (byte)'\n' || value == (byte)'\v' || value == (byte)'\f' || value == (byte)'\r';
    }
}
