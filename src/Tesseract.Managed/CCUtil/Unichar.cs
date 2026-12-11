// Port of Tesseract 5.5.5 include/tesseract/unichar.h and src/ccutil/unichar.cpp.
// Upstream strings are NUL-terminated UTF-8 byte strings and every length in
// this file is a byte count, so the primary API works on bytes. String
// overloads encode a managed string to UTF-8 first; a length argument is
// always a UTF-8 byte count, as upstream. Invalid UTF-8 is handled exactly
// as upstream handles it (see the individual methods); no replacement
// characters are introduced here.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Direction of text in a word, from unichar.h.</summary>
public enum StrongScriptDirection
{
    /// <summary>Upstream value DIR_NEUTRAL.</summary>
    DIR_NEUTRAL = 0,
    /// <summary>Upstream value DIR_LEFT_TO_RIGHT.</summary>
    DIR_LEFT_TO_RIGHT = 1,
    /// <summary>Upstream value DIR_RIGHT_TO_LEFT.</summary>
    DIR_RIGHT_TO_LEFT = 2,
    /// <summary>Upstream value DIR_MIX.</summary>
    DIR_MIX = 3
}

/// <summary>A single Unicode character or a ligature expansion, from unichar.h.</summary>
internal sealed class UNICHAR
{
    // unichar.h: UNICHAR_LEN.
    internal const int UNICHAR_LEN = 30;

    // unichar.h: INVALID_UNICHAR_ID.
    internal const int INVALID_UNICHAR_ID = -1;

    // unichar.h: INVALID_UNICHAR.
    internal const string INVALID_UNICHAR = "__INVALID_UNICHAR__";

    // unichar.h: INVALID_UNICHAR as UTF-8 bytes, the managed equivalent of the char array.
    internal static readonly byte[] invalid_unichar_bytes = Encoding.UTF8.GetBytes(INVALID_UNICHAR);

    // unichar.cpp: UNI_MAX_LEGAL_UTF32.
    private const int UniMaxLegalUtf32 = 0x0010FFFF;

    private readonly byte[] chars = new byte[UNICHAR_LEN];

    /// <summary>UNICHAR constructor from unichar.h: an empty unichar.</summary>
    public UNICHAR()
    {
    }

    // unichar.cpp: UNICHAR::UNICHAR(const char*, int).
    // len < 0 means a NUL-terminated string. Bytes past the end of the span
    // read as zero, which is the NUL terminator upstream reads past a
    // truncated sequence in the underlying buffer.
    public UNICHAR(ReadOnlySpan<byte> utf8Str, int len)
    {
        var effectiveLen = len;
        if (effectiveLen < 0)
        {
            effectiveLen = 0;
            while (effectiveLen < UNICHAR_LEN && effectiveLen < utf8Str.Length && utf8Str[effectiveLen] != 0)
            {
                effectiveLen++;
            }
        }
        var totalLen = 0;
        var step = 0;
        while (totalLen < effectiveLen)
        {
            step = utf8_step_at(utf8Str, totalLen);
            if (totalLen + step > UNICHAR_LEN)
            {
                break;
            }
            if (step == 0)
            {
                break;
            }
            var i = 1;
            while (i < step)
            {
                var current = totalLen + i < utf8Str.Length ? utf8Str[totalLen + i] : (byte)0;
                if ((current & 0xc0) != 0x80)
                {
                    break;
                }
                i++;
            }
            if (i < step)
            {
                break;
            }
            totalLen += step;
        }
        for (var i = 0; i < totalLen; i++)
        {
            chars[i] = i < utf8Str.Length ? utf8Str[i] : (byte)0;
        }
        if (totalLen < UNICHAR_LEN)
        {
            chars[UNICHAR_LEN - 1] = (byte)totalLen;
            while (totalLen < UNICHAR_LEN - 1)
            {
                chars[totalLen] = 0;
                totalLen++;
            }
        }
    }

    // unichar.cpp: UNICHAR::UNICHAR(const char*, int) with a NUL-terminated string.
    public UNICHAR(ReadOnlySpan<byte> utf8Str)
        : this(utf8Str, -1)
    {
    }

    // Managed convenience for the byte constructor above: the managed string
    // is encoded as UTF-8, so an embedded NUL ends the string as upstream.
    public UNICHAR(string utf8Str)
        : this(Encoding.UTF8.GetBytes(utf8Str ?? string.Empty), -1)
    {
    }

    // unichar.cpp: UNICHAR::UNICHAR(int). Illegal values give an empty unichar,
    // except that values below 0x80 (including negative ones) take the first
    // branch exactly as upstream does.
    public UNICHAR(int unicode)
    {
        const int bytemask = 0xBF;
        const int bytemark = 0x80;
        if (unicode < 0x80)
        {
            chars[UNICHAR_LEN - 1] = 1;
            chars[2] = 0;
            chars[1] = 0;
            chars[0] = unchecked((byte)unicode);
        }
        else if (unicode < 0x800)
        {
            chars[UNICHAR_LEN - 1] = 2;
            chars[2] = 0;
            chars[1] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[0] = unchecked((byte)(unicode | 0xc0));
        }
        else if (unicode < 0x10000)
        {
            chars[UNICHAR_LEN - 1] = 3;
            chars[2] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[1] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[0] = unchecked((byte)(unicode | 0xe0));
        }
        else if (unicode <= UniMaxLegalUtf32)
        {
            chars[UNICHAR_LEN - 1] = 4;
            chars[3] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[2] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[1] = unchecked((byte)((unicode | bytemark) & bytemask));
            unicode >>= 6;
            chars[0] = unchecked((byte)(unicode | 0xf0));
        }
        else
        {
            Array.Clear(chars, 0, chars.Length);
        }
    }

    // unichar.cpp: UNICHAR::first_uni.
    public int first_uni()
    {
        var utf8Offsets = new int[] { 0, 0, 0x3080, 0xE2080, 0x3C82080 };
        var uni = 0;
        var len = utf8_step(chars.AsSpan());
        var srcIndex = 0;
        if (len == 4)
        {
            uni += chars[srcIndex++];
            uni <<= 6;
        }
        if (len == 3 || len == 4)
        {
            uni += chars[srcIndex++];
            uni <<= 6;
        }
        if (len == 2 || len == 3 || len == 4)
        {
            uni += chars[srcIndex++];
            uni <<= 6;
        }
        if (len >= 1 && len <= 4)
        {
            uni += chars[srcIndex++];
        }
        uni -= utf8Offsets[len];
        return uni;
    }

    // unichar.h: UNICHAR::utf8_len.
    public int utf8_len()
    {
        var len = (sbyte)chars[UNICHAR_LEN - 1];
        return len >= 0 && len < UNICHAR_LEN ? len : UNICHAR_LEN;
    }

    // unichar.h: UNICHAR::utf8. The returned span has utf8_len() bytes and is
    // not NUL terminated, as upstream.
    public ReadOnlySpan<byte> utf8()
    {
        return chars.AsSpan(0, utf8_len());
    }

    // unichar.cpp: UNICHAR::utf8_str. Returns a terminated copy: the bytes of
    // utf8() followed by one zero byte.
    public byte[] utf8_str()
    {
        var len = utf8_len();
        var result = new byte[len + 1];
        Array.Copy(chars, result, len);
        result[len] = 0;
        return result;
    }

    // unichar.cpp: UNICHAR::utf8_step. The 256-entry table in upstream is:
    // 0x00-0x7f -> 1, 0x80-0xbf -> 0, 0xc0-0xdf -> 2, 0xe0-0xef -> 3,
    // 0xf0-0xf7 -> 4, 0xf8-0xff -> 0.
    public static int utf8_step(ReadOnlySpan<byte> utf8Str)
    {
        if (utf8Str.IsEmpty)
        {
            return 1;
        }
        return utf8_step_byte(utf8Str[0]);
    }

    // unichar.cpp: UNICHAR::utf8_step at an offset. Past the end reads as the
    // NUL terminator upstream would read, which has step 1.
    internal static int utf8_step_at(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset >= data.Length)
        {
            return 1;
        }
        return utf8_step_byte(data[offset]);
    }

    // unichar.cpp: utf8_bytes table lookup by first byte.
    private static int utf8_step_byte(byte value)
    {
        if (value < 0x80)
        {
            return 1;
        }
        if (value < 0xc0)
        {
            return 0;
        }
        if (value < 0xe0)
        {
            return 2;
        }
        if (value < 0xf0)
        {
            return 3;
        }
        if (value < 0xf8)
        {
            return 4;
        }
        return 0;
    }

    // unichar.h: UNICHAR::begin.
    public static const_iterator begin(byte[] utf8Str, int byteLength)
    {
        return new const_iterator(utf8Str, 0, byteLength);
    }

    // unichar.h: UNICHAR::begin for a managed string; byteLength is a UTF-8 byte count.
    public static const_iterator begin(string utf8Str, int byteLength)
    {
        return begin(Encoding.UTF8.GetBytes(utf8Str ?? string.Empty), byteLength);
    }

    // unichar.h: UNICHAR::end.
    public static const_iterator end(byte[] utf8Str, int byteLength)
    {
        return new const_iterator(utf8Str, byteLength, byteLength);
    }

    // unichar.h: UNICHAR::end for a managed string; byteLength is a UTF-8 byte count.
    public static const_iterator end(string utf8Str, int byteLength)
    {
        return end(Encoding.UTF8.GetBytes(utf8Str ?? string.Empty), byteLength);
    }

    // unichar.cpp: UNICHAR::UTF8ToUTF32. Returns an empty array if the input
    // contains invalid UTF-8, including a truncated trailing sequence.
    public static int[] UTF8ToUTF32(ReadOnlySpan<byte> utf8Str)
    {
        var utf8Length = 0;
        while (utf8Length < utf8Str.Length && utf8Str[utf8Length] != 0)
        {
            utf8Length++;
        }
        var unicodes = new List<int>();
        var index = 0;
        while (index < utf8Length)
        {
            var remaining = utf8Length - index;
            var step = utf8_step_at(utf8Str, index);
            if (step <= 0 || step > remaining)
            {
                return Array.Empty<int>();
            }
            var uch = new UNICHAR(utf8Str.Slice(index), step);
            unicodes.Add(uch.first_uni());
            index += step;
        }
        return unicodes.ToArray();
    }

    // Managed convenience for UTF8ToUTF32 above: the string is encoded as UTF-8 first.
    public static int[] UTF8ToUTF32(string utf8Str)
    {
        return UTF8ToUTF32(Encoding.UTF8.GetBytes(utf8Str ?? string.Empty).AsSpan());
    }

    // unichar.cpp: UNICHAR::UTF32ToUTF8. Returns an empty array if the input
    // contains an invalid unicode.
    public static byte[] UTF32ToUTF8(ReadOnlySpan<int> str32)
    {
        var result = new List<byte>();
        foreach (var ch in str32)
        {
            var uniCh = new UNICHAR(ch);
            if (uniCh.utf8_len() > 0 && utf8_step(uniCh.utf8()) > 0)
            {
                var step = utf8_step(uniCh.utf8());
                for (var i = 0; i < step; i++)
                {
                    result.Add(uniCh.chars[i]);
                }
            }
            else
            {
                return Array.Empty<byte>();
            }
        }
        return result.ToArray();
    }

    // Managed convenience for UTF32ToUTF8 above: the result is decoded as UTF-8.
    public static string UTF32ToUTF8String(ReadOnlySpan<int> str32)
    {
        return Encoding.UTF8.GetString(UTF32ToUTF8(str32));
    }

    /// <summary>Iterator over the codepoints of a UTF-8 byte string, from unichar.h.</summary>
    public sealed class const_iterator
    {
        private readonly byte[] data;
        private readonly int length;
        private int index;

        // unichar.h: const_iterator::const_iterator. The iterator does not copy
        // the underlying array, as upstream.
        internal const_iterator(byte[] utf8Data, int position, int byteLength)
        {
            Debug.Assert(utf8Data != null);
            data = utf8Data ?? Array.Empty<byte>();
            index = position;
            length = byteLength;
        }

        // Copy constructor, explicit in C# because iterators are classes here.
        public const_iterator(const_iterator other)
        {
            Debug.Assert(other != null);
            data = other!.data;
            index = other.index;
            length = other.length;
        }

        // unichar.cpp: const_iterator::operator++. Advances by one UTF-8
        // character, or by one byte with a log message at an illegal byte.
        public void Increment()
        {
            Debug.Assert(data != null);
            var step = utf8_step_at(data.AsSpan(), index);
            if (step == 0)
            {
                TessLog.TPrintf("ERROR: Illegal UTF8 encountered.\n");
                for (var i = 0; i < 5 && index + i < data.Length && data[index + i] != 0; i++)
                {
                    var shown = unchecked((uint)(sbyte)data[index + i]);
                    TessLog.TPrintf("Index " + i + " char = 0x" + shown.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + "\n");
                }
                step = 1;
            }
            index += step;
        }

        // unichar.h: const_iterator::operator++.
        public static const_iterator operator ++(const_iterator it)
        {
            it.Increment();
            return it;
        }

        // unichar.cpp: const_iterator::operator*. The UCS-4 value at the
        // current position, or a space at an illegal UTF-8 value.
        public int Current
        {
            get
            {
                Debug.Assert(data != null);
                var len = utf8_step_at(data.AsSpan(), index);
                if (len == 0)
                {
                    TessLog.TPrintf("WARNING: Illegal UTF8 encountered\n");
                    return ' ';
                }
                var uch = new UNICHAR(index <= data.Length ? data.AsSpan(index) : ReadOnlySpan<byte>.Empty, len);
                return uch.first_uni();
            }
        }

        // unichar.cpp: const_iterator::get_utf8. Writes the UTF-8 encoding of
        // the current codepoint into the buffer without a terminator and
        // returns the number of bytes written. Illegal values write a space.
        public int get_utf8(Span<byte> buf)
        {
            Debug.Assert(data != null);
            var len = utf8_step_at(data.AsSpan(), index);
            if (len == 0)
            {
                TessLog.TPrintf("WARNING: Illegal UTF8 encountered\n");
                if (buf.Length > 0)
                {
                    buf[0] = (byte)' ';
                }
                return 1;
            }
            for (var i = 0; i < len && i < buf.Length; i++)
            {
                buf[i] = index + i < data.Length ? data[index + i] : (byte)0;
            }
            return len;
        }

        // unichar.cpp: const_iterator::utf8_len.
        public int utf8_len()
        {
            Debug.Assert(data != null);
            var len = utf8_step_at(data.AsSpan(), index);
            if (len == 0)
            {
                TessLog.TPrintf("WARNING: Illegal UTF8 encountered\n");
                return 1;
            }
            return len;
        }

        // unichar.cpp: const_iterator::is_legal.
        public bool is_legal()
        {
            return utf8_step_at(data.AsSpan(), index) > 0;
        }

        // unichar.h: const_iterator::utf8_data. The bytes from the current
        // position to the end position given to begin/end.
        public ReadOnlySpan<byte> utf8_data()
        {
            if (index < 0 || index >= length || index >= data.Length)
            {
                return ReadOnlySpan<byte>.Empty;
            }
            var end = Math.Min(length, data.Length);
            return data.AsSpan(index, end - index);
        }

        // Current byte offset in the underlying array, for the remaining
        // length computation in UTF8ToUTF32 upstream.
        internal int position_index => index;

        // unichar.h: const_iterator equality compares the underlying pointer,
        // here the array reference and the offset in it.
        public static bool operator ==(const_iterator? lhs, const_iterator? rhs)
        {
            if (ReferenceEquals(lhs, rhs))
            {
                return true;
            }
            if (lhs is null || rhs is null)
            {
                return false;
            }
            return ReferenceEquals(lhs.data, rhs.data) && lhs.index == rhs.index;
        }

        // unichar.h: const_iterator inequality.
        public static bool operator !=(const_iterator? lhs, const_iterator? rhs)
        {
            return !(lhs == rhs);
        }

        // Equality consistent with operator== above.
        public override bool Equals(object? obj)
        {
            return obj is const_iterator other && this == other;
        }

        // Hash consistent with Equals above.
        public override int GetHashCode()
        {
            return HashCode.Combine(RuntimeHelpers.GetHashCode(data), index);
        }
    }
}
