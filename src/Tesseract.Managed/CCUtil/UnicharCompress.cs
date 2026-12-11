// Port of Tesseract 5.5.5 src/ccutil/unicharcompress.h and src/ccutil/unicharcompress.cpp.
//
// Not ported: ComputeEncoding, SetupDirect, Serialize, GetEncodingAsString,
// DecomposeHangul and the radical-stroke training helpers. Recognition only
// deserializes the trained recoder, or creates a pass-through recoder; codebook
// construction and serialization are used by training/checkpoint paths.

using System;
using System.Collections.Generic;
using System.IO;

namespace Tesseract.CCUtil;

/// <summary>A recoded unichar id from ccutil/unicharcompress.h.</summary>
internal sealed class RecodedCharID : IEquatable<RecodedCharID>
{
    /// <summary>Maximum code length from RecodedCharID::kMaxCodeLen.</summary>
    internal const int kMaxCodeLen = 9;

    private readonly int[] code = new int[kMaxCodeLen];
    private uint length_;

    /// <summary>Truncate from unicharcompress.h: RecodedCharID::Truncate.</summary>
    internal void Truncate(uint newLength)
    {
        length_ = newLength;
    }

    /// <summary>Set from unicharcompress.h: RecodedCharID::Set.</summary>
    internal void Set(uint index, int value)
    {
        if (index >= kMaxCodeLen)
        {
            return;
        }

        code[index] = value;
        if (length_ <= index)
        {
            length_ = index + 1;
        }
    }

    /// <summary>
    /// Resets to the state of a new RecodedCharID (unicharcompress.h: RecodedCharID::RecodedCharID):
    /// length 0 and all codes 0. Added so that the beam search can reuse two objects instead of
    /// making them on every call of ContinueContext.
    /// </summary>
    internal void Clear()
    {
        length_ = 0;
        Array.Clear(code);
    }

    /// <summary>Set3 from unicharcompress.h: RecodedCharID::Set3.</summary>
    internal void Set3(int code0, int code1, int code2)
    {
        length_ = 3;
        code[0] = code0;
        code[1] = code1;
        code[2] = code2;
    }

    /// <summary>empty from unicharcompress.h: RecodedCharID::empty.</summary>
    internal bool empty()
    {
        return length_ == 0;
    }

    /// <summary>length from unicharcompress.h: RecodedCharID::length.</summary>
    internal uint length() => length_;

    /// <summary>operator() from unicharcompress.h: RecodedCharID::operator().</summary>
    internal int this[uint index] => code[index];

    /// <summary>Hash from unicharcompress.h: RecodedCharIDHash::operator().</summary>
    internal ulong Hash64()
    {
        ulong result = 0;
        for (uint i = 0; i < length_; i++)
        {
            result ^= (ulong)(uint)code[i] << (int)(7 * i);
        }

        return result;
    }

    /// <summary>GetHashCode from unicharcompress.h: RecodedCharIDHash::operator().</summary>
    public override int GetHashCode()
    {
        var hash = Hash64();
        return unchecked((int)(hash ^ (hash >> 32)));
    }

    /// <summary>operator== from unicharcompress.h: RecodedCharID::operator==.</summary>
    public bool Equals(RecodedCharID? other)
    {
        if (other == null || length_ != other.length_)
        {
            return false;
        }

        for (uint i = 0; i < length_; i++)
        {
            if (code[i] != other.code[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>operator== from unicharcompress.h: RecodedCharID::operator==.</summary>
    public override bool Equals(object? obj)
    {
        return obj is RecodedCharID other && Equals(other);
    }

    /// <summary>DeSerialize from unicharcompress.h: RecodedCharID::DeSerialize.</summary>
    internal bool DeSerialize(TFile file)
    {
        if (!file.DeSerialize(out sbyte selfNormalized) || selfNormalized < 0 || selfNormalized > 1 ||
            !file.DeSerialize(out length_) || length_ > kMaxCodeLen)
        {
            Reset();
            return false;
        }

        if (length_ > file.RemainingBytes / sizeof(int))
        {
            Reset();
            return false;
        }

        for (uint i = 0; i < length_; i++)
        {
            if (!file.DeSerialize(out code[i]) || code[i] < 0 || code[i] >= ushort.MaxValue)
            {
                Reset();
                return false;
            }
        }

        return true;
    }

    /// <summary>Reset after a failed RecodedCharID::DeSerialize operation.</summary>
    private void Reset()
    {
        length_ = 0;
        Array.Clear(code);
    }
}

/// <summary>The loaded LSTM recoder from ccutil/unicharcompress.h.</summary>
internal sealed class UnicharCompress
{
    private const uint MaximumEncoderSize = 32768;

    private RecodedCharID[] encoder = Array.Empty<RecodedCharID>();
    private readonly Dictionary<RecodedCharID, int> decoder = new();
    private bool[] validStart = Array.Empty<bool>();
    private Dictionary<RecodedCharID, List<int>> nextCodes = new();
    private Dictionary<RecodedCharID, List<int>> finalCodes = new();
    private int codeRange;

    /// <summary>code_range from unicharcompress.h: UnicharCompress::code_range.</summary>
    internal int code_range() => codeRange;

    /// <summary>EncodeUnichar from unicharcompress.cpp: UnicharCompress::EncodeUnichar.</summary>
    internal int EncodeUnichar(uint unicharId, RecodedCharID code)
    {
        if (unicharId >= encoder.Length || code == null)
        {
            return 0;
        }

        CopyCode(encoder[unicharId], code);
        return (int)code.length();
    }

    /// <summary>DecodeUnichar from unicharcompress.cpp: UnicharCompress::DecodeUnichar.</summary>
    internal int DecodeUnichar(RecodedCharID code)
    {
        if (code == null || code.length() == 0 || code.length() > RecodedCharID.kMaxCodeLen)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }

        return decoder.TryGetValue(code, out var unicharId) ? unicharId : UNICHAR.INVALID_UNICHAR_ID;
    }

    /// <summary>IsValidFirstCode from unicharcompress.h: UnicharCompress::IsValidFirstCode.</summary>
    internal bool IsValidFirstCode(int value)
    {
        return value >= 0 && value < validStart.Length && validStart[value];
    }

    /// <summary>GetNextCodes from unicharcompress.h: UnicharCompress::GetNextCodes.</summary>
    internal IReadOnlyList<int>? GetNextCodes(RecodedCharID prefix)
    {
        return nextCodes.TryGetValue(prefix, out var codes) ? codes : null;
    }

    /// <summary>GetFinalCodes from unicharcompress.h: UnicharCompress::GetFinalCodes.</summary>
    internal IReadOnlyList<int>? GetFinalCodes(RecodedCharID prefix)
    {
        return finalCodes.TryGetValue(prefix, out var codes) ? codes : null;
    }

    /// <summary>DeSerialize from unicharcompress.cpp: UnicharCompress::DeSerialize.</summary>
    internal bool DeSerialize(TFile file)
    {
        if (file == null || !file.DeSerialize(out uint count) || count == 0 || count > MaximumEncoderSize ||
            count > (uint)(file.RemainingBytes / 5))
        {
            return false;
        }

        try
        {
            var loadedEncoder = new RecodedCharID[count];
            for (var i = 0; i < loadedEncoder.Length; i++)
            {
                var code = new RecodedCharID();
                if (!code.DeSerialize(file) || code.empty())
                {
                    return false;
                }
                loadedEncoder[i] = code;
            }

            if (!TrySetupDecoder(loadedEncoder, out var loadedCodeRange, out var loadedDecoder,
                out var loadedValidStart, out var loadedNextCodes, out var loadedFinalCodes))
            {
                return false;
            }

            encoder = loadedEncoder;
            codeRange = loadedCodeRange;
            decoder.Clear();
            foreach (var pair in loadedDecoder)
            {
                decoder.Add(pair.Key, pair.Value);
            }
            validStart = loadedValidStart;
            nextCodes = loadedNextCodes;
            finalCodes = loadedFinalCodes;
            return true;
        }
        catch (OutOfMemoryException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>SetupPassThrough from unicharcompress.cpp: UnicharCompress::SetupPassThrough.</summary>
    internal void SetupPassThrough(UNICHARSET unicharset)
    {
        var codes = new List<RecodedCharID>(unicharset.size());
        for (uint id = 0; id < unicharset.size(); id++)
        {
            var code = new RecodedCharID();
            code.Set(0, (int)id);
            codes.Add(code);
        }
        if (!unicharset.has_special_codes())
        {
            var nullCode = new RecodedCharID();
            nullCode.Set(0, unicharset.size());
            codes.Add(nullCode);
        }

        SetupDecoderFromCodes(codes.ToArray());
    }

    /// <summary>SetupDecoder from unicharcompress.cpp: UnicharCompress::SetupDecoder.</summary>
    private void SetupDecoderFromCodes(RecodedCharID[] codes)
    {
        if (!TrySetupDecoder(codes, out codeRange, out var newDecoder, out var newValidStart,
            out var newNextCodes, out var newFinalCodes))
        {
            throw new InvalidDataException("Invalid recoder codes.");
        }

        encoder = codes;
        decoder.Clear();
        foreach (var pair in newDecoder)
        {
            decoder.Add(pair.Key, pair.Value);
        }
        validStart = newValidStart;
        nextCodes = newNextCodes;
        finalCodes = newFinalCodes;
    }

    /// <summary>SetupDecoder from unicharcompress.cpp: UnicharCompress::SetupDecoder.</summary>
    /// <summary>SetupDecoder from unicharcompress.cpp: UnicharCompress::SetupDecoder.</summary>
    private static bool TrySetupDecoder(RecodedCharID[] codes, out int range,
        out Dictionary<RecodedCharID, int> newDecoder, out bool[] newValidStart,
        out Dictionary<RecodedCharID, List<int>> newNextCodes,
        out Dictionary<RecodedCharID, List<int>> newFinalCodes)
    {
        range = 0;
        newDecoder = new Dictionary<RecodedCharID, int>();
        newValidStart = Array.Empty<bool>();
        newNextCodes = new Dictionary<RecodedCharID, List<int>>();
        newFinalCodes = new Dictionary<RecodedCharID, List<int>>();
        var maximum = -1;
        foreach (var code in codes)
        {
            if (code == null || code.length() == 0 || code.length() > RecodedCharID.kMaxCodeLen)
            {
                return false;
            }

            for (uint i = 0; i < code.length(); i++)
            {
                var value = code[i];
                if (value < 0 || value >= ushort.MaxValue)
                {
                    return false;
                }
                maximum = Math.Max(maximum, value);
            }
        }

        range = maximum + 1;
        newValidStart = new bool[range];
        for (var id = 0; id < codes.Length; id++)
        {
            var code = codes[id];
            newDecoder[code] = id;
            newValidStart[code[0]] = true;
            var prefix = CloneCode(code);
            var length = code.length() - 1;
            prefix.Truncate(length);
            if (!newFinalCodes.TryGetValue(prefix, out var finals))
            {
                finals = new List<int>();
                finals.Add(code[(uint)length]);
                newFinalCodes.Add(CloneCode(prefix), finals);
                while (length > 0)
                {
                    length--;
                    prefix.Truncate(length);
                    if (!newNextCodes.TryGetValue(prefix, out var next))
                    {
                        next = new List<int>();
                        next.Add(code[(uint)length]);
                        newNextCodes.Add(CloneCode(prefix), next);
                    }
                    else
                    {
                        if (!next.Contains(code[(uint)length]))
                        {
                            next.Add(code[(uint)length]);
                        }
                        break;
                    }
                }
            }
            else if (!finals.Contains(code[(uint)length]))
            {
                finals.Add(code[(uint)length]);
            }
        }

        return true;
    }

    /// <summary>Cleanup from unicharcompress.cpp: UnicharCompress::Cleanup.</summary>
    private void Cleanup()
    {
        encoder = Array.Empty<RecodedCharID>();
        decoder.Clear();
        validStart = Array.Empty<bool>();
        nextCodes.Clear();
        finalCodes.Clear();
        codeRange = 0;
    }

    /// <summary>Copy a RecodedCharID code for EncodeUnichar.</summary>
    private static void CopyCode(RecodedCharID source, RecodedCharID destination)
    {
        destination.Truncate(0);
        for (uint i = 0; i < source.length(); i++)
        {
            destination.Set(i, source[i]);
        }
    }

    /// <summary>Copy a RecodedCharID for SetupDecoder.</summary>
    private static RecodedCharID CloneCode(RecodedCharID source)
    {
        var result = new RecodedCharID();
        CopyCode(source, result);
        return result;
    }
}
