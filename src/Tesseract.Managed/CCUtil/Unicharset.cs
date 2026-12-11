// Port of Tesseract 5.5.5 src/ccutil/unicharset.h and src/ccutil/unicharset.cpp.
//
// Not ported:
// - save_to_file and save_to_string: writing a unicharset is not called by
//   recognition. The only LSTM-build caller is LSTMRecognizer::Serialize
//   (training checkpoints), plus training tools.
// - load_from_file(FILE*): there is no FILE* in managed code. The filename
//   and TFile overloads below go through the same parser as upstream
//   load_via_fgets, which is the path recognition uses (the
//   lstm-unicharset and unicharset components through TessdataManager).
// - delete_pointers_in_unichars: fragments are owned by the garbage
//   collector here; clear() drops them with their slots.
// - is_null_script(const char*): no caller in the LSTM build, and upstream
//   compares string pointers against the static "NULL" string, which the
//   copied script table entries never match.
// - UnicityTable (unicity_table.h): UNICHARSET does not use it. Its users
//   are the legacy font tables (tessedit CollectFonts is inside
//   #ifndef DISABLED_LEGACY_ENGINE), which this build does not port.
//
// Representations, normed strings and cleanup results are UTF-8 byte
// strings, as upstream char strings are. Lengths are byte counts. Script
// names are managed strings. String overloads encode to UTF-8 first.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Special unichar ids present in every unicharset, from unicharset.h.</summary>
internal enum SpecialUnicharCodes
{
    UNICHAR_SPACE,
    UNICHAR_JOINED,
    UNICHAR_BROKEN,
    SPECIAL_UNICHAR_CODES_COUNT
}

/// <summary>Flag for unichar_insert, from unicharset.h.</summary>
internal enum OldUncleanUnichars
{
    kFalse,
    kTrue
}

/// <summary>The set of characters used by the engine, from unicharset.h.</summary>
internal sealed class UNICHARSET
{
    // unicharset.h: UNICHARSET::Direction (ICU 2.0 UCharDirection values).
    internal enum Direction
    {
        U_LEFT_TO_RIGHT = 0,
        U_RIGHT_TO_LEFT = 1,
        U_EUROPEAN_NUMBER = 2,
        U_EUROPEAN_NUMBER_SEPARATOR = 3,
        U_EUROPEAN_NUMBER_TERMINATOR = 4,
        U_ARABIC_NUMBER = 5,
        U_COMMON_NUMBER_SEPARATOR = 6,
        U_BLOCK_SEPARATOR = 7,
        U_SEGMENT_SEPARATOR = 8,
        U_WHITE_SPACE_NEUTRAL = 9,
        U_OTHER_NEUTRAL = 10,
        U_LEFT_TO_RIGHT_EMBEDDING = 11,
        U_LEFT_TO_RIGHT_OVERRIDE = 12,
        U_RIGHT_TO_LEFT_ARABIC = 13,
        U_RIGHT_TO_LEFT_EMBEDDING = 14,
        U_RIGHT_TO_LEFT_OVERRIDE = 15,
        U_POP_DIRECTIONAL_FORMAT = 16,
        U_DIR_NON_SPACING_MARK = 17,
        U_BOUNDARY_NEUTRAL = 18,
        U_FIRST_STRONG_ISOLATE = 19,
        U_LEFT_TO_RIGHT_ISOLATE = 20,
        U_RIGHT_TO_LEFT_ISOLATE = 21,
        U_POP_DIRECTIONAL_ISOLATE = 22,
        U_CHAR_DIRECTION_COUNT = 23
    }

    // dict/matchdefs.h: MAX_NUM_CLASSES.
    internal const int MaxNumClasses = 32767;

    // unicharset.h: kSpecialUnicharCodes, in enum order.
    internal static readonly string[] kSpecialUnicharCodes = { " ", "Joined", "|Broken|0|1" };

    // unicharset.cpp: kCustomLigatures (private use ligatures, without the terminator row).
    internal static readonly string[][] kCustomLigatures =
    {
        new[] { "ct", "\uE003" },
        new[] { "\u017Fh", "\uE006" },
        new[] { "\u017Fi", "\uE007" },
        new[] { "\u017Fl", "\uE008" },
        new[] { "\u017F\u017F", "\uE009" }
    };

    // unicharset.cpp: kCleanupMaps.
    private static readonly string[][] kCleanupMaps =
    {
        new[] { "\u0640", "" },
        new[] { "\uFB01", "fi" },
        new[] { "\uFB02", "fl" }
    };

    // Cleanup maps as UTF-8 bytes, built once from the strings above.
    private static readonly byte[][] kCleanupMapKeyBytes = BuildCleanupBytes(true);
    private static readonly byte[][] kCleanupMapValueBytes = BuildCleanupBytes(false);

    // unicharset.cpp: null_script.
    private const string null_script = "NULL";

    // unicharset.cpp: property bit masks.
    private const int ISALPHA_MASK = 0x1;
    private const int ISLOWER_MASK = 0x2;
    private const int ISUPPER_MASK = 0x4;
    private const int ISDIGIT_MASK = 0x8;
    private const int ISPUNCTUATION_MASK = 0x10;

    // unicharset.cpp: kMeanlineThreshold, kMinXHeightFraction, kMinCapHeightFraction.
    private const int kMeanlineThreshold = 220;
    private const double kMinXHeightFraction = 0.25;
    private const double kMinCapHeightFraction = 0.05;

    // unicharset.h: UNICHAR_PROPERTIES.
    private sealed class UNICHAR_PROPERTIES
    {
        public bool isalpha;
        public bool islower;
        public bool isupper;
        public bool isdigit;
        public bool ispunctuation;
        public bool isngram;
        public bool enabled;
        public byte min_bottom;
        public byte max_bottom;
        public byte min_top;
        public byte max_top;
        public float width;
        public float width_sd;
        public float bearing;
        public float bearing_sd;
        public float advance;
        public float advance_sd;
        public int script_id;
        public int other_case;
        public Direction direction;
        public int mirror;
        public List<int> normed_ids = new List<int>();
        public byte[] normed = Array.Empty<byte>();
        public CHAR_FRAGMENT? fragment;

        // unicharset.cpp: UNICHAR_PROPERTIES::UNICHAR_PROPERTIES.
        public UNICHAR_PROPERTIES()
        {
            Init();
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::Init.
        public void Init()
        {
            isalpha = false;
            islower = false;
            isupper = false;
            isdigit = false;
            ispunctuation = false;
            isngram = false;
            enabled = false;
            SetRangesOpen();
            script_id = 0;
            other_case = 0;
            mirror = 0;
            normed = Array.Empty<byte>();
            direction = Direction.U_LEFT_TO_RIGHT;
            fragment = null;
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::SetRangesOpen.
        public void SetRangesOpen()
        {
            min_bottom = 0;
            max_bottom = 255;
            min_top = 0;
            max_top = 255;
            width = 0.0f;
            width_sd = 0.0f;
            bearing = 0.0f;
            bearing_sd = 0.0f;
            advance = 0.0f;
            advance_sd = 0.0f;
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::SetRangesEmpty.
        public void SetRangesEmpty()
        {
            min_bottom = 255;
            max_bottom = 0;
            min_top = 255;
            max_top = 0;
            width = 0.0f;
            width_sd = 0.0f;
            bearing = 0.0f;
            bearing_sd = 0.0f;
            advance = 0.0f;
            advance_sd = 0.0f;
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::AnyRangeEmpty.
        public bool AnyRangeEmpty()
        {
            return width == 0.0f || advance == 0.0f;
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::ExpandRangesFrom.
        public void ExpandRangesFrom(UNICHAR_PROPERTIES src)
        {
            Helpers.UpdateRange(src.min_bottom, ref min_bottom, ref max_bottom);
            Helpers.UpdateRange(src.max_bottom, ref min_bottom, ref max_bottom);
            Helpers.UpdateRange(src.min_top, ref min_top, ref max_top);
            Helpers.UpdateRange(src.max_top, ref min_top, ref max_top);
            if (src.width_sd > width_sd)
            {
                width = src.width;
                width_sd = src.width_sd;
            }
            if (src.bearing_sd > bearing_sd)
            {
                bearing = src.bearing;
                bearing_sd = src.bearing_sd;
            }
            if (src.advance_sd > advance_sd)
            {
                advance = src.advance;
                advance_sd = src.advance_sd;
            }
        }

        // unicharset.cpp: UNICHAR_PROPERTIES::CopyFrom. Everything is copied
        // except the fragment pointer, which keeps its current value.
        public void CopyFrom(UNICHAR_PROPERTIES src)
        {
            var savedFragment = fragment;
            isalpha = src.isalpha;
            islower = src.islower;
            isupper = src.isupper;
            isdigit = src.isdigit;
            ispunctuation = src.ispunctuation;
            isngram = src.isngram;
            enabled = src.enabled;
            min_bottom = src.min_bottom;
            max_bottom = src.max_bottom;
            min_top = src.min_top;
            max_top = src.max_top;
            width = src.width;
            width_sd = src.width_sd;
            bearing = src.bearing;
            bearing_sd = src.bearing_sd;
            advance = src.advance;
            advance_sd = src.advance_sd;
            script_id = src.script_id;
            other_case = src.other_case;
            direction = src.direction;
            mirror = src.mirror;
            normed_ids = new List<int>(src.normed_ids);
            normed = (byte[])src.normed.Clone();
            fragment = savedFragment;
        }
    }

    // unicharset.h: UNICHAR_SLOT. The representation is stored without the
    // NUL terminator upstream keeps in its fixed buffer.
    private sealed class UNICHAR_SLOT
    {
        public byte[] representation = Array.Empty<byte>();
        // The result of id_to_unichar_ext, computed on first use. Never changed after that (the representation is
        // fixed once the slot is in the list), so concurrent first uses only compute the same value twice.
        public byte[]? ext_representation;
        public readonly UNICHAR_PROPERTIES properties = new UNICHAR_PROPERTIES();
    }

    private readonly List<UNICHAR_SLOT> unichars = new List<UNICHAR_SLOT>();
    private readonly UNICHARMAP ids = new UNICHARMAP();
    private readonly List<string> script_table = new List<string>();
    private bool top_bottom_set_;
    private bool script_has_upper_lower_;
    private bool script_has_xheight_;
    private bool old_style_included_;
    private int null_sid_;
    private int common_sid_;
    private int latin_sid_;
    private int cyrillic_sid_;
    private int greek_sid_;
    private int han_sid_;
    private int hiragana_sid_;
    private int katakana_sid_;
    private int thai_sid_;
    private int hangul_sid_;
    private int default_sid_;

    // unicharset.cpp: UNICHARSET::UNICHARSET.
    public UNICHARSET()
    {
        clear();
        for (var i = 0; i < (int)SpecialUnicharCodes.SPECIAL_UNICHAR_CODES_COUNT; i++)
        {
            unichar_insert(kSpecialUnicharCodes[i]);
            if (i == (int)SpecialUnicharCodes.UNICHAR_JOINED)
            {
                set_isngram(i, true);
            }
        }
    }

    // unicharset.h: UNICHARSET::clear.
    public void clear()
    {
        script_table.Clear();
        unichars.Clear();
        ids.clear();
        top_bottom_set_ = false;
        script_has_upper_lower_ = false;
        script_has_xheight_ = false;
        old_style_included_ = false;
        null_sid_ = 0;
        common_sid_ = 0;
        latin_sid_ = 0;
        cyrillic_sid_ = 0;
        greek_sid_ = 0;
        han_sid_ = 0;
        hiragana_sid_ = 0;
        katakana_sid_ = 0;
        thai_sid_ = 0;
        hangul_sid_ = 0;
        default_sid_ = 0;
    }

    // unicharset.h: UNICHARSET::size.
    public int size()
    {
        return unichars.Count;
    }

    // unicharset.h: UNICHARSET::contains_unichar_id.
    public bool contains_unichar_id(int unicharId)
    {
        return (uint)unicharId < (uint)unichars.Count;
    }

    // Slot access with the ASSERT_HOST check upstream performs on id access.
    private UNICHAR_SLOT slot_checked(int id, string caller)
    {
        if (!contains_unichar_id(id))
        {
            throw new TessErrorException(caller + ": unichar id out of range: " + id);
        }
        return unichars[id];
    }

    // unicharset.cpp: UNICHARSET::unichar_to_id(const char*).
    public int unichar_to_id(ReadOnlySpan<byte> unicharRepr)
    {
        var cleaned = old_style_included_ ? CStr(unicharRepr).ToArray() : CleanupString(unicharRepr);
        return ids.contains(cleaned.AsSpan(), cleaned.Length) ? ids.unichar_to_id(cleaned.AsSpan(), cleaned.Length) : UNICHAR.INVALID_UNICHAR_ID;
    }

    // Managed convenience for unichar_to_id above.
    public int unichar_to_id(string unicharRepr)
    {
        return unichar_to_id(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::unichar_to_id(const char*, int). The length
    // is a byte count into the buffer; the buffer must hold that many bytes.
    public int unichar_to_id(ReadOnlySpan<byte> unicharRepr, int length)
    {
        Debug.Assert(length > 0 && length <= UNICHAR.UNICHAR_LEN);
        ReadOnlySpan<byte> cleaned;
        byte[]? owned = null;
        if (!old_style_included_)
        {
            owned = CleanupString(unicharRepr, length);
            cleaned = owned.AsSpan();
        }
        else
        {
            var take = Math.Min(length, unicharRepr.Length);
            if (take < 0)
            {
                take = 0;
            }
            cleaned = unicharRepr.Slice(0, take);
        }
        return ids.contains(cleaned, cleaned.Length) ? ids.unichar_to_id(cleaned, cleaned.Length) : UNICHAR.INVALID_UNICHAR_ID;
    }

    // Managed convenience for unichar_to_id above; length is a UTF-8 byte count.
    public int unichar_to_id(string unicharRepr, int length)
    {
        return unichar_to_id(StringBytes(unicharRepr).AsSpan(), length);
    }

    // unicharset.cpp: UNICHARSET::step.
    public int step(ReadOnlySpan<byte> str)
    {
        var encoding = new List<int>();
        var lengths = new List<byte>();
        encode_string(str, true, encoding, lengths, out _);
        if (encoding.Count == 0 || encoding[0] == UNICHAR.INVALID_UNICHAR_ID)
        {
            return 0;
        }
        return lengths[0];
    }

    // Managed convenience for step above.
    public int step(string str)
    {
        return step(StringBytes(str).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::encodable_string.
    public bool encodable_string(ReadOnlySpan<byte> str, out uint firstBadPosition)
    {
        var encoding = new List<int>();
        return encode_string(str, true, encoding, null, out firstBadPosition);
    }

    // Managed convenience for encodable_string above.
    public bool encodable_string(string str, out uint firstBadPosition)
    {
        return encodable_string(StringBytes(str).AsSpan(), out firstBadPosition);
    }

    // unicharset.cpp: UNICHARSET::encode_string(const char*, bool, ...).
    public bool encode_string(ReadOnlySpan<byte> str, bool giveUpOnFailure, List<int> encoding, List<byte>? lengths, out uint encodedLength)
    {
        Debug.Assert(encoding != null);
        if (encoding == null)
        {
            throw new TessErrorException("encode_string: encoding is null");
        }
        var workingEncoding = new List<int>();
        var workingLengths = new List<byte>();
        var bestLengths = new List<byte>();
        encoding.Clear();
        var strLength = CStrLength(str);
        var strPos = 0u;
        var perfect = true;
        while (strPos < (uint)strLength)
        {
            encode_string(str, (int)strPos, strLength, workingEncoding, workingLengths, ref strPos, encoding, bestLengths);
            if (strPos < (uint)strLength)
            {
                perfect = false;
                if (giveUpOnFailure)
                {
                    break;
                }
                var stepLength = UNICHAR.utf8_step_at(str, (int)strPos);
                if (stepLength == 0)
                {
                    stepLength = 1;
                }
                encoding.Add(UNICHAR.INVALID_UNICHAR_ID);
                bestLengths.Add((byte)stepLength);
                strPos += (uint)stepLength;
                workingEncoding = new List<int>(encoding);
                workingLengths = new List<byte>(bestLengths);
            }
        }
        if (lengths != null)
        {
            lengths.Clear();
            lengths.AddRange(bestLengths);
        }
        encodedLength = strPos;
        return perfect;
    }

    // Managed convenience for encode_string above.
    public bool encode_string(string str, bool giveUpOnFailure, List<int> encoding, List<byte>? lengths, out uint encodedLength)
    {
        return encode_string(StringBytes(str).AsSpan(), giveUpOnFailure, encoding, lengths, out encodedLength);
    }

    // unicharset.cpp: UNICHARSET::encode_string recursive version.
    private void encode_string(ReadOnlySpan<byte> str, int strIndex, int strLength, List<int> encoding, List<byte> lengths, ref uint bestTotalLength, List<int> bestEncoding, List<byte> bestLengths)
    {
        if (strIndex > (int)bestTotalLength)
        {
            bestTotalLength = (uint)strIndex;
            bestEncoding.Clear();
            bestEncoding.AddRange(encoding);
            bestLengths.Clear();
            bestLengths.AddRange(lengths);
        }
        if (strIndex == strLength)
        {
            return;
        }
        var encodingIndex = encoding.Count;
        var length = ids.minmatch(str.Slice(strIndex));
        if (length == 0 || strIndex + length > strLength)
        {
            return;
        }
        while (true)
        {
            if (ids.contains(str.Slice(strIndex), length))
            {
                var id = ids.unichar_to_id(str.Slice(strIndex), length);
                encoding.Add(id);
                lengths.Add((byte)length);
                encode_string(str, strIndex + length, strLength, encoding, lengths, ref bestTotalLength, bestEncoding, bestLengths);
                if ((int)bestTotalLength == strLength)
                {
                    return;
                }
                encoding.RemoveRange(encodingIndex, encoding.Count - encodingIndex);
                lengths.RemoveRange(encodingIndex, lengths.Count - encodingIndex);
            }
            var stepLength = UNICHAR.utf8_step_at(str, strIndex + length);
            if (stepLength == 0)
            {
                stepLength = 1;
            }
            length += stepLength;
            if (!(length <= UNICHAR.UNICHAR_LEN && strIndex + length <= strLength))
            {
                break;
            }
        }
    }

    // unicharset.cpp: UNICHARSET::id_to_unichar.
    public byte[] id_to_unichar(int id)
    {
        if (id == UNICHAR.INVALID_UNICHAR_ID)
        {
            return (byte[])UNICHAR.invalid_unichar_bytes.Clone();
        }
        var slot = slot_checked(id, "id_to_unichar");
        return (byte[])slot.representation.Clone();
    }

    // unicharset.cpp: UNICHARSET::id_to_unichar_ext.
    public byte[] id_to_unichar_ext(int id)
    {
        if (id == UNICHAR.INVALID_UNICHAR_ID)
        {
            return (byte[])UNICHAR.invalid_unichar_bytes.Clone();
        }
        var slot = slot_checked(id, "id_to_unichar_ext");
        byte[]? ext = slot.ext_representation;
        if (ext == null)
        {
            ext = compute_unichar_ext(id, slot);
            slot.ext_representation = ext;
        }
        return (byte[])ext.Clone();
    }

    // The body of unicharset.cpp: UNICHARSET::id_to_unichar_ext after the range check: the representation, or the
    // replacement of a custom ligature of the private use area.
    private byte[] compute_unichar_ext(int id, UNICHAR_SLOT slot)
    {
        if (get_isprivate(id))
        {
            var ch = slot.representation.AsSpan();
            for (var i = 0; i < kCustomLigatures.Length; i++)
            {
                var custom = Encoding.UTF8.GetBytes(kCustomLigatures[i][1]);
                if (ch.SequenceEqual(custom.AsSpan()))
                {
                    return Encoding.UTF8.GetBytes(kCustomLigatures[i][0]);
                }
            }
        }
        return (byte[])slot.representation.Clone();
    }

    // unicharset.cpp: UNICHARSET::debug_utf8_str.
    public static byte[] debug_utf8_str(ReadOnlySpan<byte> str)
    {
        var bytes = CStr(str);
        var result = new List<byte>(bytes.ToArray());
        result.AddRange(Encoding.ASCII.GetBytes(" ["));
        var stepLength = 1;
        var i = 0;
        while (i < bytes.Length)
        {
            stepLength = UNICHAR.utf8_step_at(bytes, i);
            string hex;
            if (stepLength == 0)
            {
                stepLength = 1;
                hex = unchecked((uint)(sbyte)bytes[i]).ToString("x", CultureInfo.InvariantCulture);
            }
            else
            {
                var ch = new UNICHAR(bytes.Slice(i), stepLength);
                hex = unchecked((uint)ch.first_uni()).ToString("x", CultureInfo.InvariantCulture);
            }
            result.AddRange(Encoding.ASCII.GetBytes(hex));
            result.Add((byte)' ');
            i += stepLength;
        }
        result.Add((byte)']');
        return result.ToArray();
    }

    // Managed convenience for debug_utf8_str above.
    public static string debug_utf8_str(string str)
    {
        return Encoding.UTF8.GetString(debug_utf8_str(StringBytes(str).AsSpan()));
    }

    // unicharset.cpp: UNICHARSET::debug_str(int).
    public byte[] debug_str(int id)
    {
        if (id == UNICHAR.INVALID_UNICHAR_ID)
        {
            return id_to_unichar(id);
        }
        var fragment = get_fragment(id);
        if (fragment != null)
        {
            return fragment.to_string();
        }
        var str = id_to_unichar(id);
        var result = new List<byte>(debug_utf8_str(str.AsSpan()));
        if (get_isalpha(id))
        {
            if (get_islower(id))
            {
                result.Add((byte)'a');
            }
            else if (get_isupper(id))
            {
                result.Add((byte)'A');
            }
            else
            {
                result.Add((byte)'x');
            }
        }
        if (get_isdigit(id))
        {
            result.Add((byte)'0');
        }
        if (get_ispunctuation(id))
        {
            result.Add((byte)'p');
        }
        return result.ToArray();
    }

    // unicharset.h: UNICHARSET::debug_str(const char*).
    public byte[] debug_str(ReadOnlySpan<byte> unicharRepr)
    {
        return debug_str(unichar_to_id(unicharRepr));
    }

    // Managed convenience for debug_str above.
    public string debug_str(string unicharRepr)
    {
        return Encoding.UTF8.GetString(debug_str(StringBytes(unicharRepr).AsSpan()));
    }

    // unicharset.cpp: UNICHARSET::set_normed_ids.
    public void set_normed_ids(int unicharId)
    {
        var slot = slot_checked(unicharId, "set_normed_ids");
        slot.properties.normed_ids.Clear();
        var representation = slot.representation;
        if (unicharId == (int)SpecialUnicharCodes.UNICHAR_SPACE && representation.Length > 0 && representation[0] == (byte)' ')
        {
            slot.properties.normed_ids.Add((int)SpecialUnicharCodes.UNICHAR_SPACE);
        }
        else if (!encode_string(slot.properties.normed.AsSpan(), true, slot.properties.normed_ids, null, out _))
        {
            slot.properties.normed_ids.Clear();
            slot.properties.normed_ids.Add(unicharId);
        }
    }

    // unicharset.cpp: UNICHARSET::get_isprivate.
    public bool get_isprivate(int unicharId)
    {
        var uc = new UNICHAR(id_to_unichar(unicharId).AsSpan(), -1);
        var uni = uc.first_uni();
        return uni >= 0xE000 && uni <= 0xF8FF;
    }

    // unicharset.cpp: UNICHARSET::set_ranges_empty.
    public void set_ranges_empty()
    {
        foreach (var slot in unichars)
        {
            slot.properties.SetRangesEmpty();
        }
    }

    // unicharset.cpp: UNICHARSET::PartialSetPropertiesFromOther.
    public void PartialSetPropertiesFromOther(int startIndex, UNICHARSET src)
    {
        Debug.Assert(src != null);
        for (var ch = startIndex; ch < unichars.Count; ch++)
        {
            var utf8 = id_to_unichar(ch);
            var properties = new UNICHAR_PROPERTIES();
            if (src.GetStrProperties(utf8.AsSpan(), properties))
            {
                var script = src.get_script_from_script_id(properties.script_id);
                properties.script_id = add_script(script);
                var otherCase = src.id_to_unichar(properties.other_case);
                if (contains_unichar(otherCase.AsSpan()))
                {
                    properties.other_case = unichar_to_id(otherCase.AsSpan());
                }
                else
                {
                    properties.other_case = ch;
                }
                var mirrorStr = src.id_to_unichar(properties.mirror);
                if (contains_unichar(mirrorStr.AsSpan()))
                {
                    properties.mirror = unichar_to_id(mirrorStr.AsSpan());
                }
                else
                {
                    properties.mirror = ch;
                }
                unichars[ch].properties.CopyFrom(properties);
                set_normed_ids(ch);
            }
        }
    }

    // unicharset.h: UNICHARSET::SetPropertiesFromOther.
    public void SetPropertiesFromOther(UNICHARSET src)
    {
        PartialSetPropertiesFromOther(0, src);
    }

    // unicharset.cpp: UNICHARSET::ExpandRangesFromOther.
    public void ExpandRangesFromOther(UNICHARSET src)
    {
        Debug.Assert(src != null);
        for (var ch = 0; ch < unichars.Count; ch++)
        {
            var utf8 = id_to_unichar(ch);
            var properties = new UNICHAR_PROPERTIES();
            if (src.GetStrProperties(utf8.AsSpan(), properties))
            {
                unichars[ch].properties.ExpandRangesFrom(properties);
            }
        }
    }

    // unicharset.cpp: UNICHARSET::CopyFrom.
    public void CopyFrom(UNICHARSET src)
    {
        Debug.Assert(src != null);
        clear();
        for (var ch = 0; ch < src.unichars.Count; ch++)
        {
            var srcProps = src.unichars[ch].properties;
            var utf8 = src.id_to_unichar(ch);
            unichar_insert_backwards_compatible(utf8.AsSpan());
            unichars[ch].properties.ExpandRangesFrom(srcProps);
        }
        PartialSetPropertiesFromOther(0, src);
    }

    // unicharset.cpp: UNICHARSET::AppendOtherUnicharset.
    public void AppendOtherUnicharset(UNICHARSET src)
    {
        Debug.Assert(src != null);
        var initialUsed = unichars.Count;
        for (var ch = 0; ch < src.unichars.Count; ch++)
        {
            var srcProps = src.unichars[ch].properties;
            var utf8 = src.id_to_unichar(ch);
            var id = unichars.Count;
            if (contains_unichar(utf8.AsSpan()))
            {
                id = unichar_to_id(utf8.AsSpan());
                unichars[id].properties.ExpandRangesFrom(srcProps);
            }
            else
            {
                unichar_insert_backwards_compatible(utf8.AsSpan());
                unichars[id].properties.SetRangesEmpty();
            }
        }
        PartialSetPropertiesFromOther(initialUsed, src);
    }

    // unicharset.cpp: UNICHARSET::SizesDistinct.
    public bool SizesDistinct(int id1, int id2)
    {
        var first = slot_checked(id1, "SizesDistinct");
        var second = slot_checked(id2, "SizesDistinct");
        var overlap = Math.Min(first.properties.max_top, second.properties.max_top) - Math.Max(first.properties.min_top, second.properties.min_top);
        return overlap <= 0;
    }

    // unicharset.cpp: UNICHARSET::GetStrProperties.
    private bool GetStrProperties(ReadOnlySpan<byte> utf8Str, UNICHAR_PROPERTIES props)
    {
        props.Init();
        props.SetRangesEmpty();
        var totalUnicodes = 0;
        var encoding = new List<int>();
        if (!encode_string(utf8Str, true, encoding, null, out _))
        {
            return false;
        }
        foreach (var id in encoding)
        {
            var srcProps = unichars[id].properties;
            if (srcProps.isalpha)
            {
                props.isalpha = true;
            }
            if (srcProps.islower)
            {
                props.islower = true;
            }
            if (srcProps.isupper)
            {
                props.isupper = true;
            }
            if (srcProps.isdigit)
            {
                props.isdigit = true;
            }
            if (srcProps.ispunctuation)
            {
                props.ispunctuation = true;
            }
            if (srcProps.isngram)
            {
                props.isngram = true;
            }
            if (srcProps.enabled)
            {
                props.enabled = true;
            }
            Helpers.UpdateRange(srcProps.min_bottom, ref props.min_bottom, ref props.max_bottom);
            Helpers.UpdateRange(srcProps.max_bottom, ref props.min_bottom, ref props.max_bottom);
            Helpers.UpdateRange(srcProps.min_top, ref props.min_top, ref props.max_top);
            Helpers.UpdateRange(srcProps.max_top, ref props.min_top, ref props.max_top);
            var bearing = props.advance + srcProps.bearing;
            if (totalUnicodes == 0 || bearing < props.bearing)
            {
                props.bearing = bearing;
                props.bearing_sd = props.advance_sd + srcProps.bearing_sd;
            }
            props.advance += srcProps.advance;
            props.advance_sd += srcProps.advance_sd;
            props.width = srcProps.width;
            props.width_sd = srcProps.width_sd;
            if (totalUnicodes == 0)
            {
                props.script_id = srcProps.script_id;
                props.other_case = srcProps.other_case;
                props.mirror = srcProps.mirror;
                props.direction = srcProps.direction;
            }
            props.normed = ConcatBytes(props.normed, srcProps.normed);
            totalUnicodes++;
        }
        if (totalUnicodes > 1)
        {
            props.width = props.advance - props.bearing;
            props.width_sd = props.advance_sd + props.bearing_sd;
        }
        return totalUnicodes > 0;
    }

    // unicharset.cpp: UNICHARSET::get_properties(int).
    public uint get_properties(int unicharId)
    {
        var properties = 0u;
        if (get_isalpha(unicharId))
        {
            properties |= ISALPHA_MASK;
        }
        if (get_islower(unicharId))
        {
            properties |= ISLOWER_MASK;
        }
        if (get_isupper(unicharId))
        {
            properties |= ISUPPER_MASK;
        }
        if (get_isdigit(unicharId))
        {
            properties |= ISDIGIT_MASK;
        }
        if (get_ispunctuation(unicharId))
        {
            properties |= ISPUNCTUATION_MASK;
        }
        return properties;
    }

    // unicharset.h: UNICHARSET::get_properties(const char*).
    public uint get_properties(ReadOnlySpan<byte> unicharRepr)
    {
        return get_properties(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_properties above.
    public uint get_properties(string unicharRepr)
    {
        return get_properties(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::get_chartype(int).
    public byte get_chartype(int unicharId)
    {
        if (get_isupper(unicharId))
        {
            return (byte)'A';
        }
        if (get_islower(unicharId))
        {
            return (byte)'a';
        }
        if (get_isalpha(unicharId))
        {
            return (byte)'x';
        }
        if (get_isdigit(unicharId))
        {
            return (byte)'0';
        }
        if (get_ispunctuation(unicharId))
        {
            return (byte)'p';
        }
        return 0;
    }

    // unicharset.h: UNICHARSET::get_chartype(const char*).
    public byte get_chartype(ReadOnlySpan<byte> unicharRepr)
    {
        return get_chartype(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_chartype above.
    public byte get_chartype(string unicharRepr)
    {
        return get_chartype(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::unichar_insert.
    public void unichar_insert(ReadOnlySpan<byte> unicharRepr, OldUncleanUnichars oldStyle)
    {
        if (oldStyle == OldUncleanUnichars.kTrue)
        {
            old_style_included_ = true;
        }
        var cleaned = old_style_included_ ? CStr(unicharRepr).ToArray() : CleanupString(unicharRepr);
        if (cleaned.Length != 0 && !ids.contains(cleaned.AsSpan(), cleaned.Length))
        {
            if (!old_style_included_)
            {
                var encoding = new List<int>();
                if (encode_string(cleaned.AsSpan(), true, encoding, null, out _))
                {
                    return;
                }
            }
            var slot = new UNICHAR_SLOT();
            unichars.Add(slot);
            var representation = new List<byte>();
            var index = 0;
            var srcIndex = 0;
            while (true)
            {
                if (index >= UNICHAR.UNICHAR_LEN)
                {
                    slot.representation = representation.ToArray();
                    TessLog.TPrintf("Utf8 buffer too big, size>" + UNICHAR.UNICHAR_LEN + " for " + Encoding.UTF8.GetString(CStr(unicharRepr)) + "\n");
                    return;
                }
                representation.Add(cleaned[srcIndex]);
                index++;
                srcIndex++;
                if (srcIndex >= cleaned.Length || cleaned[srcIndex] == 0)
                {
                    break;
                }
            }
            slot.representation = representation.ToArray();
            set_script(unichars.Count - 1, null_script);
            var frag = CHAR_FRAGMENT.parse_from_string(slot.representation.AsSpan());
            slot.properties.fragment = frag;
            if (frag != null && contains_unichar(frag.get_unichar().AsSpan()))
            {
                slot.properties.script_id = get_script(frag.get_unichar().AsSpan());
            }
            slot.properties.enabled = true;
            ids.insert(slot.representation.AsSpan(), unichars.Count - 1);
        }
    }

    // unicharset.h: UNICHARSET::unichar_insert with the default flag.
    public void unichar_insert(ReadOnlySpan<byte> unicharRepr)
    {
        unichar_insert(unicharRepr, OldUncleanUnichars.kFalse);
    }

    // Managed convenience for unichar_insert above.
    public void unichar_insert(string unicharRepr)
    {
        unichar_insert(StringBytes(unicharRepr).AsSpan());
    }

    // Managed convenience for unichar_insert above.
    public void unichar_insert(string unicharRepr, OldUncleanUnichars oldStyle)
    {
        unichar_insert(StringBytes(unicharRepr).AsSpan(), oldStyle);
    }

    // unicharset.h: UNICHARSET::unichar_insert_backwards_compatible.
    public void unichar_insert_backwards_compatible(ReadOnlySpan<byte> unicharRepr)
    {
        var cleaned = CleanupString(unicharRepr);
        if (!cleaned.AsSpan().SequenceEqual(CStr(unicharRepr)))
        {
            unichar_insert(unicharRepr, OldUncleanUnichars.kTrue);
        }
        else
        {
            var oldSize = size();
            unichar_insert(unicharRepr, OldUncleanUnichars.kFalse);
            if (size() == oldSize)
            {
                unichar_insert(unicharRepr, OldUncleanUnichars.kTrue);
            }
        }
    }

    // Managed convenience for unichar_insert_backwards_compatible above.
    public void unichar_insert_backwards_compatible(string unicharRepr)
    {
        unichar_insert_backwards_compatible(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::contains_unichar(const char*).
    public bool contains_unichar(ReadOnlySpan<byte> unicharRepr)
    {
        var cleaned = old_style_included_ ? CStr(unicharRepr).ToArray() : CleanupString(unicharRepr);
        return ids.contains(cleaned.AsSpan(), cleaned.Length);
    }

    // Managed convenience for contains_unichar above.
    public bool contains_unichar(string unicharRepr)
    {
        return contains_unichar(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::contains_unichar(const char*, int).
    public bool contains_unichar(ReadOnlySpan<byte> unicharRepr, int length)
    {
        if (length == 0)
        {
            return false;
        }
        ReadOnlySpan<byte> cleaned;
        byte[]? owned = null;
        if (!old_style_included_)
        {
            owned = CleanupString(unicharRepr, length);
            cleaned = owned.AsSpan();
        }
        else
        {
            var take = Math.Min(length, unicharRepr.Length);
            if (take < 0)
            {
                take = 0;
            }
            cleaned = unicharRepr.Slice(0, take);
        }
        return ids.contains(cleaned, cleaned.Length);
    }

    // Managed convenience for contains_unichar above; length is a byte count.
    public bool contains_unichar(string unicharRepr, int length)
    {
        return contains_unichar(StringBytes(unicharRepr).AsSpan(), length);
    }

    // unicharset.cpp: UNICHARSET::eq.
    public bool eq(int unicharId, ReadOnlySpan<byte> unicharRepr)
    {
        return CStr(id_to_unichar(unicharId).AsSpan()).SequenceEqual(CStr(unicharRepr));
    }

    // Managed convenience for eq above.
    public bool eq(int unicharId, string unicharRepr)
    {
        return eq(unicharId, StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.cpp: UNICHARSET::load_from_file(TFile*, bool) through load_via_fgets.
    public bool load_from_file(TFile file, bool skipFragments = false)
    {
        if (file == null)
        {
            return false;
        }
        return load_via_fgets(file, skipFragments);
    }

    // unicharset.h: UNICHARSET::load_from_file(const char*, bool). The file is
    // opened first, as upstream, so a missing file leaves the set unchanged.
    public bool load_from_file(string fileName, bool skipFragments = false)
    {
        var file = new TFile();
        if (fileName == null || !file.Open(fileName))
        {
            return false;
        }
        return load_via_fgets(file, skipFragments);
    }

    // Managed equivalent of load_from_file(TFile*) for an in-memory
    // unicharset text, such as a TessdataManager component buffer.
    public bool load_from_inmemory_file(byte[] data, bool skipFragments = false)
    {
        var file = new TFile();
        if (data == null || !file.Open(data))
        {
            return false;
        }
        return load_via_fgets(file, skipFragments);
    }

    // unicharset.cpp: UNICHARSET::load_via_fgets. Reads 255-byte fgets chunks
    // from the TFile, as upstream reads them with fgets into a 256 byte buffer.
    private bool load_via_fgets(TFile file, bool skipFragments)
    {
        clear();
        var buffer = new byte[256];
        var firstCount = file.FGets(buffer.AsSpan());
        if (firstCount == 0)
        {
            return false;
        }
        if (!TryParseCount(CStr(buffer.AsSpan(0, firstCount)), out var unicharsetSize))
        {
            return false;
        }
        if (unicharsetSize <= 0)
        {
            return false;
        }
        if (unicharsetSize > MaxNumClasses)
        {
            TessLog.TPrintf("Error: unicharset has " + unicharsetSize + " characters, more than MAX_NUM_CLASSES " + MaxNumClasses + "\n");
            return false;
        }
        for (var id = 0; id < unicharsetSize; id++)
        {
            var script = Encoding.UTF8.GetBytes(null_script);
            var minBottom = 0;
            var maxBottom = 255;
            var minTop = 0;
            var maxTop = 255;
            var width = 0.0f;
            var widthSd = 0.0f;
            var bearing = 0.0f;
            var bearingSd = 0.0f;
            var advance = 0.0f;
            var advanceSd = 0.0f;
            var direction = (int)Direction.U_LEFT_TO_RIGHT;
            var otherCase = unicharsetSize;
            var mirror = unicharsetSize;
            var count = file.FGets(buffer.AsSpan());
            if (count == 0)
            {
                return false;
            }
            var parser = new LineParser(CStr(buffer.AsSpan(0, count)));
            byte[] unicharToken = Array.Empty<byte>();
            var properties = 0u;
            parser.ExtractString(255, ref unicharToken);
            parser.ExtractUIntHex(ref properties);
            if (parser.fail)
            {
                return false;
            }
            var position = parser.position;
            byte[] normed = Array.Empty<byte>();
            byte c1 = 0;
            byte c2 = 0;
            byte c3 = 0;
            byte c4 = 0;
            byte c5 = 0;
            byte c6 = 0;
            byte c7 = 0;
            byte c8 = 0;
            byte c9 = 0;
            var parsed = false;
            parser.ExtractInt(ref minBottom);
            parser.ExtractChar(ref c1);
            parser.ExtractInt(ref maxBottom);
            parser.ExtractChar(ref c2);
            parser.ExtractInt(ref minTop);
            parser.ExtractChar(ref c3);
            parser.ExtractInt(ref maxTop);
            parser.ExtractChar(ref c4);
            parser.ExtractFloat(ref width);
            parser.ExtractChar(ref c5);
            parser.ExtractFloat(ref widthSd);
            parser.ExtractChar(ref c6);
            parser.ExtractFloat(ref bearing);
            parser.ExtractChar(ref c7);
            parser.ExtractFloat(ref bearingSd);
            parser.ExtractChar(ref c8);
            parser.ExtractFloat(ref advance);
            parser.ExtractChar(ref c9);
            parser.ExtractFloat(ref advanceSd);
            parser.ExtractString(63, ref script);
            parser.ExtractInt(ref otherCase);
            parser.ExtractInt(ref direction);
            parser.ExtractInt(ref mirror);
            parser.ExtractString(63, ref normed);
            if (!parser.fail && c1 == (byte)',' && c2 == (byte)',' && c3 == (byte)',' && c4 == (byte)',' && c5 == (byte)',' && c6 == (byte)',' && c7 == (byte)',' && c8 == (byte)',' && c9 == (byte)',')
            {
                parsed = true;
            }
            if (!parsed)
            {
                parser.ResetTo(position);
                parser.ExtractInt(ref minBottom);
                parser.ExtractChar(ref c1);
                parser.ExtractInt(ref maxBottom);
                parser.ExtractChar(ref c2);
                parser.ExtractInt(ref minTop);
                parser.ExtractChar(ref c3);
                parser.ExtractInt(ref maxTop);
                parser.ExtractChar(ref c4);
                parser.ExtractFloat(ref width);
                parser.ExtractChar(ref c5);
                parser.ExtractFloat(ref widthSd);
                parser.ExtractChar(ref c6);
                parser.ExtractFloat(ref bearing);
                parser.ExtractChar(ref c7);
                parser.ExtractFloat(ref bearingSd);
                parser.ExtractChar(ref c8);
                parser.ExtractFloat(ref advance);
                parser.ExtractChar(ref c9);
                parser.ExtractFloat(ref advanceSd);
                parser.ExtractString(63, ref script);
                parser.ExtractInt(ref otherCase);
                parser.ExtractInt(ref direction);
                parser.ExtractInt(ref mirror);
                if (!parser.fail && c1 == (byte)',' && c2 == (byte)',' && c3 == (byte)',' && c4 == (byte)',' && c5 == (byte)',' && c6 == (byte)',' && c7 == (byte)',' && c8 == (byte)',' && c9 == (byte)',')
                {
                    parsed = true;
                }
            }
            if (!parsed)
            {
                parser.ResetTo(position);
                parser.ExtractInt(ref minBottom);
                parser.ExtractChar(ref c1);
                parser.ExtractInt(ref maxBottom);
                parser.ExtractChar(ref c2);
                parser.ExtractInt(ref minTop);
                parser.ExtractChar(ref c3);
                parser.ExtractInt(ref maxTop);
                parser.ExtractString(63, ref script);
                parser.ExtractInt(ref otherCase);
                parser.ExtractInt(ref direction);
                parser.ExtractInt(ref mirror);
                if (!parser.fail && c1 == (byte)',' && c2 == (byte)',' && c3 == (byte)',')
                {
                    parsed = true;
                }
            }
            if (!parsed)
            {
                parser.ResetTo(position);
                parser.ExtractInt(ref minBottom);
                parser.ExtractChar(ref c1);
                parser.ExtractInt(ref maxBottom);
                parser.ExtractChar(ref c2);
                parser.ExtractInt(ref minTop);
                parser.ExtractChar(ref c3);
                parser.ExtractInt(ref maxTop);
                parser.ExtractString(63, ref script);
                parser.ExtractInt(ref otherCase);
                if (!parser.fail && c1 == (byte)',' && c2 == (byte)',' && c3 == (byte)',')
                {
                    parsed = true;
                }
            }
            if (!parsed)
            {
                parser.ResetTo(position);
                parser.ExtractString(63, ref script);
                parser.ExtractInt(ref otherCase);
                if (!parser.fail)
                {
                    parsed = true;
                }
            }
            if (!parsed)
            {
                parser.ResetTo(position);
                parser.ExtractString(63, ref script);
            }
            if (skipFragments)
            {
                var frag = CHAR_FRAGMENT.parse_from_string(unicharToken.AsSpan());
                if (frag != null && frag.get_total() > 1)
                {
                    continue;
                }
            }
            if (unicharToken.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes("NULL")))
            {
                unichar_insert(Encoding.UTF8.GetBytes(" "));
            }
            else
            {
                unichar_insert_backwards_compatible(unicharToken.AsSpan());
            }
            if (size() != id + 1)
            {
                return false;
            }
            set_isalpha(id, (properties & ISALPHA_MASK) != 0);
            set_islower(id, (properties & ISLOWER_MASK) != 0);
            set_isupper(id, (properties & ISUPPER_MASK) != 0);
            set_isdigit(id, (properties & ISDIGIT_MASK) != 0);
            set_ispunctuation(id, (properties & ISPUNCTUATION_MASK) != 0);
            set_isngram(id, false);
            set_script(id, Encoding.UTF8.GetString(script));
            unichars[id].properties.enabled = true;
            set_top_bottom(id, minBottom, maxBottom, minTop, maxTop);
            set_width_stats(id, width, widthSd);
            set_bearing_stats(id, bearing, bearingSd);
            set_advance_stats(id, advance, advanceSd);
            set_direction(id, (Direction)direction);
            set_other_case(id, otherCase < unicharsetSize ? otherCase : id);
            set_mirror(id, mirror < unicharsetSize ? mirror : id);
            set_normed(id, normed.Length > 0 ? normed.AsSpan() : unicharToken.AsSpan());
        }
        post_load_setup();
        return true;
    }

    // sscanf with %d for the first line of load_via_fgets.
    private static bool TryParseCount(ReadOnlySpan<byte> line, out int size)
    {
        size = 0;
        var p = 0;
        while (p < line.Length && IsSpaceByte(line[p]))
        {
            p++;
        }
        var negative = false;
        if (p < line.Length && (line[p] == (byte)'+' || line[p] == (byte)'-'))
        {
            negative = line[p] == (byte)'-';
            p++;
        }
        if (p >= line.Length || !IsDigitByte(line[p]))
        {
            return false;
        }
        ulong magnitude = 0;
        var overflow = false;
        while (p < line.Length && IsDigitByte(line[p]))
        {
            if (!overflow)
            {
                magnitude = magnitude * 10 + (ulong)(line[p] - (byte)'0');
                if (magnitude > 2147483648UL)
                {
                    overflow = true;
                }
            }
            p++;
        }
        if (overflow)
        {
            return false;
        }
        if (negative)
        {
            size = magnitude == 2147483648UL ? int.MinValue : -(int)magnitude;
        }
        else
        {
            if (magnitude > 2147483647UL)
            {
                return false;
            }
            size = (int)magnitude;
        }
        return true;
    }

    // Emulation of the std::istringstream extractions load_via_fgets uses,
    // with libstdc++ failure effects: a failed arithmetic extraction stores
    // zero (or the clamped limit on overflow) and sets the fail flag, later
    // extractions in the same attempt do nothing, and a failed string
    // extraction at end of input leaves the target unchanged.
    private sealed class LineParser
    {
        private readonly byte[] data;
        private int pos;

        public LineParser(ReadOnlySpan<byte> line)
        {
            data = line.ToArray();
            pos = 0;
            fail = false;
        }

        public bool fail { get; private set; }

        public int position => pos;

        public void ResetTo(int savedPosition)
        {
            pos = savedPosition;
            fail = false;
        }

        private void SkipWhitespace()
        {
            while (pos < data.Length && IsSpaceByte(data[pos]))
            {
                pos++;
            }
        }

        // operator>>(char*) with a width limit.
        public bool ExtractString(int width, ref byte[] target)
        {
            if (fail)
            {
                return false;
            }
            SkipWhitespace();
            if (pos >= data.Length)
            {
                fail = true;
                return false;
            }
            var start = pos;
            while (pos < data.Length && !IsSpaceByte(data[pos]) && pos - start < width)
            {
                pos++;
            }
            target = new byte[pos - start];
            Array.Copy(data, start, target, 0, target.Length);
            return true;
        }

        // operator>>(char): one non-whitespace character.
        public bool ExtractChar(ref byte target)
        {
            if (fail)
            {
                return false;
            }
            SkipWhitespace();
            if (pos >= data.Length)
            {
                fail = true;
                return false;
            }
            target = data[pos];
            pos++;
            return true;
        }

        // operator>>(int) in decimal.
        public bool ExtractInt(ref int target)
        {
            if (fail)
            {
                return false;
            }
            SkipWhitespace();
            if (pos >= data.Length)
            {
                target = 0;
                fail = true;
                return false;
            }
            var p = pos;
            var negative = false;
            if (data[p] == (byte)'+' || data[p] == (byte)'-')
            {
                negative = data[p] == (byte)'-';
                p++;
            }
            if (p >= data.Length || !IsDigitByte(data[p]))
            {
                target = 0;
                fail = true;
                pos = p;
                return false;
            }
            ulong magnitude = 0;
            var overflow = false;
            while (p < data.Length && IsDigitByte(data[p]))
            {
                if (!overflow)
                {
                    magnitude = magnitude * 10 + (ulong)(data[p] - (byte)'0');
                    if (magnitude > 2147483648UL)
                    {
                        overflow = true;
                    }
                }
                p++;
            }
            pos = p;
            if (overflow)
            {
                target = negative ? int.MinValue : int.MaxValue;
                fail = true;
                return false;
            }
            if (negative)
            {
                target = magnitude == 2147483648UL ? int.MinValue : -(int)magnitude;
                return true;
            }
            if (magnitude > 2147483647UL)
            {
                target = int.MaxValue;
                fail = true;
                return false;
            }
            target = (int)magnitude;
            return true;
        }

        // operator>>(unsigned) in hex, with an optional 0x prefix.
        public bool ExtractUIntHex(ref uint target)
        {
            if (fail)
            {
                return false;
            }
            SkipWhitespace();
            if (pos >= data.Length)
            {
                target = 0;
                fail = true;
                return false;
            }
            var p = pos;
            var negative = false;
            if (data[p] == (byte)'+' || data[p] == (byte)'-')
            {
                negative = data[p] == (byte)'-';
                p++;
            }
            if (p + 2 < data.Length && data[p] == (byte)'0' && (data[p + 1] == (byte)'x' || data[p + 1] == (byte)'X') && IsHexDigitByte(data[p + 2]))
            {
                p += 2;
            }
            if (p >= data.Length || !IsHexDigitByte(data[p]))
            {
                target = 0;
                fail = true;
                pos = p;
                return false;
            }
            ulong magnitude = 0;
            var overflow = false;
            while (p < data.Length && IsHexDigitByte(data[p]))
            {
                if (!overflow)
                {
                    magnitude = magnitude * 16 + (ulong)HexValueByte(data[p]);
                    if (magnitude > uint.MaxValue)
                    {
                        overflow = true;
                    }
                }
                p++;
            }
            pos = p;
            if (overflow)
            {
                target = uint.MaxValue;
                fail = true;
                return false;
            }
            target = negative ? unchecked(0u - (uint)magnitude) : (uint)magnitude;
            return true;
        }

        // operator>>(float) in the classic locale: a decimal prefix only.
        // Words such as inf and nan are not accepted by libstdc++ num_get
        // for float, and overflow stores the finite limit with fail set.
        public bool ExtractFloat(ref float target)
        {
            if (fail)
            {
                return false;
            }
            SkipWhitespace();
            if (pos >= data.Length)
            {
                target = 0.0f;
                fail = true;
                return false;
            }
            var start = pos;
            var p = pos;
            if (data[p] == (byte)'+' || data[p] == (byte)'-')
            {
                p++;
            }
            var digitsBefore = 0;
            while (p < data.Length && IsDigitByte(data[p]))
            {
                p++;
                digitsBefore++;
            }
            var digitsAfter = 0;
            if (p < data.Length && data[p] == (byte)'.')
            {
                p++;
                while (p < data.Length && IsDigitByte(data[p]))
                {
                    p++;
                    digitsAfter++;
                }
            }
            if (digitsBefore == 0 && digitsAfter == 0)
            {
                target = 0.0f;
                fail = true;
                pos = p;
                return false;
            }
            if (p < data.Length && (data[p] == (byte)'e' || data[p] == (byte)'E'))
            {
                var q = p + 1;
                if (q < data.Length && (data[q] == (byte)'+' || data[q] == (byte)'-'))
                {
                    q++;
                }
                var exponentDigits = 0;
                while (q < data.Length && IsDigitByte(data[q]))
                {
                    q++;
                    exponentDigits++;
                }
                if (exponentDigits > 0)
                {
                    p = q;
                }
            }
            var token = Encoding.ASCII.GetString(data, start, p - start);
            pos = p;
            float parsed;
            try
            {
                parsed = float.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                parsed = token.StartsWith("-", StringComparison.Ordinal) ? float.NegativeInfinity : float.PositiveInfinity;
            }
            if (float.IsInfinity(parsed))
            {
                target = parsed > 0 ? float.MaxValue : float.MinValue;
                fail = true;
                return false;
            }
            target = parsed;
            return true;
        }
    }

    // unicharset.cpp: UNICHARSET::post_load_setup.
    public void post_load_setup()
    {
        var netCaseAlphas = 0;
        var xHeightAlphas = 0;
        var capHeightAlphas = 0;
        top_bottom_set_ = false;
        for (var id = 0; id < unichars.Count; id++)
        {
            get_top_bottom(id, out var minBottom, out var maxBottom, out var minTop, out var maxTop);
            if (minTop > 0)
            {
                top_bottom_set_ = true;
            }
            if (get_isalpha(id))
            {
                if (get_islower(id) || get_isupper(id))
                {
                    netCaseAlphas++;
                }
                else
                {
                    netCaseAlphas--;
                }
                if (minTop < kMeanlineThreshold && maxTop < kMeanlineThreshold)
                {
                    xHeightAlphas++;
                }
                else if (minTop > kMeanlineThreshold && maxTop > kMeanlineThreshold)
                {
                    capHeightAlphas++;
                }
            }
            set_normed_ids(id);
        }
        script_has_upper_lower_ = netCaseAlphas > 0;
        script_has_xheight_ = script_has_upper_lower_ || (xHeightAlphas > capHeightAlphas * kMinXHeightFraction && capHeightAlphas > xHeightAlphas * kMinCapHeightFraction);
        null_sid_ = get_script_id_from_name(null_script);
        if (null_sid_ != 0)
        {
            throw new TessErrorException("post_load_setup: null script is not at id 0");
        }
        common_sid_ = get_script_id_from_name("Common");
        latin_sid_ = get_script_id_from_name("Latin");
        cyrillic_sid_ = get_script_id_from_name("Cyrillic");
        greek_sid_ = get_script_id_from_name("Greek");
        han_sid_ = get_script_id_from_name("Han");
        hiragana_sid_ = get_script_id_from_name("Hiragana");
        katakana_sid_ = get_script_id_from_name("Katakana");
        thai_sid_ = get_script_id_from_name("Thai");
        hangul_sid_ = get_script_id_from_name("Hangul");
        var scriptCounts = new int[script_table.Count];
        for (var id = 0; id < unichars.Count; id++)
        {
            if (get_isalpha(id))
            {
                scriptCounts[get_script(id)]++;
            }
        }
        default_sid_ = 0;
        for (var s = 1; s < script_table.Count; s++)
        {
            if (scriptCounts[s] > scriptCounts[default_sid_] && s != common_sid_)
            {
                default_sid_ = s;
            }
        }
    }

    // unicharset.cpp: UNICHARSET::major_right_to_left.
    public bool major_right_to_left()
    {
        var ltrCount = 0;
        var rtlCount = 0;
        for (var id = 0; id < unichars.Count; id++)
        {
            var dir = get_direction(id);
            if (dir == Direction.U_LEFT_TO_RIGHT)
            {
                ltrCount++;
            }
            if (dir == Direction.U_RIGHT_TO_LEFT || dir == Direction.U_RIGHT_TO_LEFT_ARABIC || dir == Direction.U_ARABIC_NUMBER)
            {
                rtlCount++;
            }
        }
        return rtlCount > ltrCount;
    }

    // unicharset.cpp: UNICHARSET::set_black_and_whitelist.
    public void set_black_and_whitelist(byte[]? blacklist, byte[]? whitelist, byte[]? unblacklist)
    {
        var defEnabled = whitelist == null || whitelist.Length == 0 || whitelist[0] == 0;
        foreach (var slot in unichars)
        {
            slot.properties.enabled = defEnabled;
        }
        if (!defEnabled)
        {
            var encoding = new List<int>();
            encode_string(whitelist!.AsSpan(), false, encoding, null, out _);
            foreach (var id in encoding)
            {
                if (id != UNICHAR.INVALID_UNICHAR_ID)
                {
                    unichars[id].properties.enabled = true;
                }
            }
        }
        if (blacklist != null && blacklist.Length > 0 && blacklist[0] != 0)
        {
            var encoding = new List<int>();
            encode_string(blacklist.AsSpan(), false, encoding, null, out _);
            foreach (var id in encoding)
            {
                if (id != UNICHAR.INVALID_UNICHAR_ID)
                {
                    unichars[id].properties.enabled = false;
                }
            }
        }
        if (unblacklist != null && unblacklist.Length > 0 && unblacklist[0] != 0)
        {
            var encoding = new List<int>();
            encode_string(unblacklist.AsSpan(), false, encoding, null, out _);
            foreach (var id in encoding)
            {
                if (id != UNICHAR.INVALID_UNICHAR_ID)
                {
                    unichars[id].properties.enabled = true;
                }
            }
        }
    }

    // Managed convenience for set_black_and_whitelist above; null means no list.
    public void set_black_and_whitelist(string? blacklist, string? whitelist, string? unblacklist)
    {
        var blacklistBytes = blacklist == null ? null : Encoding.UTF8.GetBytes(blacklist);
        var whitelistBytes = whitelist == null ? null : Encoding.UTF8.GetBytes(whitelist);
        var unblacklistBytes = unblacklist == null ? null : Encoding.UTF8.GetBytes(unblacklist);
        set_black_and_whitelist(blacklistBytes, whitelistBytes, unblacklistBytes);
    }

    // unicharset.cpp: UNICHARSET::AnyRepeatedUnicodes.
    public bool AnyRepeatedUnicodes()
    {
        var startId = 0;
        if (has_special_codes())
        {
            startId = (int)SpecialUnicharCodes.SPECIAL_UNICHAR_CODES_COUNT;
        }
        for (var id = startId; id < unichars.Count; id++)
        {
            var unicodes = UNICHAR.UTF8ToUTF32(get_normed_unichar(id).AsSpan());
            for (var u = 1; u < unicodes.Length; u++)
            {
                if (unicodes[u - 1] == unicodes[u])
                {
                    return true;
                }
            }
        }
        return false;
    }

    // unicharset.cpp: UNICHARSET::add_script.
    public int add_script(string script)
    {
        Debug.Assert(script != null);
        var value = script ?? string.Empty;
        for (var i = 0; i < script_table.Count; i++)
        {
            if (string.Equals(script_table[i], value, StringComparison.Ordinal))
            {
                return i;
            }
        }
        script_table.Add(value);
        return script_table.Count - 1;
    }

    // unicharset.cpp: UNICHARSET::get_script_id_from_name.
    public int get_script_id_from_name(string scriptName)
    {
        Debug.Assert(scriptName != null);
        var value = scriptName ?? string.Empty;
        for (var i = 0; i < script_table.Count; i++)
        {
            if (string.Equals(script_table[i], value, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return 0;
    }

    // unicharset.cpp: UNICHARSET::CleanupString(const char*, size_t).
    public static byte[] CleanupString(ReadOnlySpan<byte> utf8Str, int length)
    {
        var result = new List<byte>();
        var index = 0;
        var remaining = length;
        while (true)
        {
            var ch = index < utf8Str.Length ? utf8Str[index] : (byte)0;
            if (ch == 0)
            {
                break;
            }
            if (remaining <= 0)
            {
                break;
            }
            remaining--;
            var keyIndex = 0;
            while (keyIndex < kCleanupMapKeyBytes.Length)
            {
                var key = kCleanupMapKeyBytes[keyIndex];
                var match = 0;
                while (match < key.Length)
                {
                    var current = index + match < utf8Str.Length ? utf8Str[index + match] : (byte)0;
                    if (key[match] != current)
                    {
                        break;
                    }
                    match++;
                }
                if (match == key.Length)
                {
                    index += match;
                    break;
                }
                keyIndex++;
            }
            if (keyIndex >= kCleanupMapKeyBytes.Length)
            {
                result.Add(ch);
                index++;
            }
            else
            {
                result.AddRange(kCleanupMapValueBytes[keyIndex]);
            }
        }
        return result.ToArray();
    }

    // unicharset.h: UNICHARSET::CleanupString(const char*) with strlen length.
    public static byte[] CleanupString(ReadOnlySpan<byte> utf8Str)
    {
        return CleanupString(utf8Str, CStrLength(utf8Str));
    }

    // Managed convenience for CleanupString above.
    public static string CleanupString(string utf8Str)
    {
        return Encoding.UTF8.GetString(CleanupString(StringBytes(utf8Str).AsSpan()));
    }

    // Managed convenience for CleanupString above; length is a byte count.
    public static string CleanupString(string utf8Str, int length)
    {
        return Encoding.UTF8.GetString(CleanupString(StringBytes(utf8Str).AsSpan(), length));
    }

    // Cleanup map keys or values as UTF-8 bytes.
    private static byte[][] BuildCleanupBytes(bool keys)
    {
        var result = new byte[kCleanupMaps.Length][];
        for (var i = 0; i < kCleanupMaps.Length; i++)
        {
            result[i] = Encoding.UTF8.GetBytes(keys ? kCleanupMaps[i][0] : kCleanupMaps[i][1]);
        }
        return result;
    }

    // unicharset.h: UNICHARSET::get_isalpha(int).
    public bool get_isalpha(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_isalpha").properties.isalpha;
    }

    // unicharset.h: UNICHARSET::get_islower(int).
    public bool get_islower(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_islower").properties.islower;
    }

    // unicharset.h: UNICHARSET::get_isupper(int).
    public bool get_isupper(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_isupper").properties.isupper;
    }

    // unicharset.h: UNICHARSET::get_isdigit(int).
    public bool get_isdigit(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_isdigit").properties.isdigit;
    }

    // unicharset.h: UNICHARSET::get_ispunctuation(int).
    public bool get_ispunctuation(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_ispunctuation").properties.ispunctuation;
    }

    // unicharset.h: UNICHARSET::get_isngram(int).
    public bool get_isngram(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return false;
        }
        return slot_checked(unicharId, "get_isngram").properties.isngram;
    }

    // unicharset.h: UNICHARSET::get_enabled(int). Upstream asserts a valid id here.
    public bool get_enabled(int unicharId)
    {
        return slot_checked(unicharId, "get_enabled").properties.enabled;
    }

    // unicharset.h: UNICHARSET::get_isalpha(const char*).
    public bool get_isalpha(ReadOnlySpan<byte> unicharRepr)
    {
        return get_isalpha(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_isalpha above.
    public bool get_isalpha(string unicharRepr)
    {
        return get_isalpha(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_isalpha(const char*, int).
    public bool get_isalpha(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_isalpha(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::get_islower(const char*).
    public bool get_islower(ReadOnlySpan<byte> unicharRepr)
    {
        return get_islower(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_islower above.
    public bool get_islower(string unicharRepr)
    {
        return get_islower(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_islower(const char*, int).
    public bool get_islower(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_islower(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::get_isupper(const char*).
    public bool get_isupper(ReadOnlySpan<byte> unicharRepr)
    {
        return get_isupper(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_isupper above.
    public bool get_isupper(string unicharRepr)
    {
        return get_isupper(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_isupper(const char*, int).
    public bool get_isupper(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_isupper(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::get_isdigit(const char*).
    public bool get_isdigit(ReadOnlySpan<byte> unicharRepr)
    {
        return get_isdigit(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_isdigit above.
    public bool get_isdigit(string unicharRepr)
    {
        return get_isdigit(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_isdigit(const char*, int).
    public bool get_isdigit(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_isdigit(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::get_ispunctuation(const char*).
    public bool get_ispunctuation(ReadOnlySpan<byte> unicharRepr)
    {
        return get_ispunctuation(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_ispunctuation above.
    public bool get_ispunctuation(string unicharRepr)
    {
        return get_ispunctuation(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_ispunctuation(const char*, int).
    public bool get_ispunctuation(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_ispunctuation(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::set_isalpha.
    public void set_isalpha(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_isalpha").properties.isalpha = value;
    }

    // unicharset.h: UNICHARSET::set_islower.
    public void set_islower(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_islower").properties.islower = value;
    }

    // unicharset.h: UNICHARSET::set_isupper.
    public void set_isupper(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_isupper").properties.isupper = value;
    }

    // unicharset.h: UNICHARSET::set_isdigit.
    public void set_isdigit(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_isdigit").properties.isdigit = value;
    }

    // unicharset.h: UNICHARSET::set_ispunctuation.
    public void set_ispunctuation(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_ispunctuation").properties.ispunctuation = value;
    }

    // unicharset.h: UNICHARSET::set_isngram.
    public void set_isngram(int unicharId, bool value)
    {
        slot_checked(unicharId, "set_isngram").properties.isngram = value;
    }

    // unicharset.h: UNICHARSET::set_script.
    public void set_script(int unicharId, string value)
    {
        slot_checked(unicharId, "set_script").properties.script_id = add_script(value);
    }

    // unicharset.h: UNICHARSET::set_other_case.
    public void set_other_case(int unicharId, int otherCase)
    {
        slot_checked(unicharId, "set_other_case").properties.other_case = otherCase;
    }

    // unicharset.h: UNICHARSET::set_direction.
    public void set_direction(int unicharId, Direction value)
    {
        slot_checked(unicharId, "set_direction").properties.direction = value;
    }

    // unicharset.h: UNICHARSET::set_mirror.
    public void set_mirror(int unicharId, int mirror)
    {
        slot_checked(unicharId, "set_mirror").properties.mirror = mirror;
    }

    // unicharset.h: UNICHARSET::set_normed.
    public void set_normed(int unicharId, ReadOnlySpan<byte> normed)
    {
        var slot = slot_checked(unicharId, "set_normed");
        slot.properties.normed = normed.ToArray();
        slot.properties.normed_ids.Clear();
    }

    // Managed convenience for set_normed above.
    public void set_normed(int unicharId, string normed)
    {
        set_normed(unicharId, StringBytes(normed).AsSpan());
    }

    // unicharset.h: UNICHARSET::top_bottom_useful.
    public bool top_bottom_useful()
    {
        return top_bottom_set_;
    }

    // unicharset.h: UNICHARSET::get_top_bottom.
    public void get_top_bottom(int unicharId, out int minBottom, out int maxBottom, out int minTop, out int maxTop)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            minBottom = 0;
            minTop = 0;
            maxBottom = 256;
            maxTop = 256;
            return;
        }
        var properties = slot_checked(unicharId, "get_top_bottom").properties;
        minBottom = properties.min_bottom;
        maxBottom = properties.max_bottom;
        minTop = properties.min_top;
        maxTop = properties.max_top;
    }

    // unicharset.h: UNICHARSET::set_top_bottom.
    public void set_top_bottom(int unicharId, int minBottom, int maxBottom, int minTop, int maxTop)
    {
        var properties = slot_checked(unicharId, "set_top_bottom").properties;
        properties.min_bottom = (byte)Helpers.ClipToRange(minBottom, 0, 255);
        properties.max_bottom = (byte)Helpers.ClipToRange(maxBottom, 0, 255);
        properties.min_top = (byte)Helpers.ClipToRange(minTop, 0, 255);
        properties.max_top = (byte)Helpers.ClipToRange(maxTop, 0, 255);
    }

    // unicharset.h: UNICHARSET::get_width_stats.
    public void get_width_stats(int unicharId, out float width, out float widthSd)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            width = 0.0f;
            widthSd = 0.0f;
            return;
        }
        var properties = slot_checked(unicharId, "get_width_stats").properties;
        width = properties.width;
        widthSd = properties.width_sd;
    }

    // unicharset.h: UNICHARSET::set_width_stats.
    public void set_width_stats(int unicharId, float width, float widthSd)
    {
        var properties = slot_checked(unicharId, "set_width_stats").properties;
        properties.width = width;
        properties.width_sd = widthSd;
    }

    // unicharset.h: UNICHARSET::get_bearing_stats.
    public void get_bearing_stats(int unicharId, out float bearing, out float bearingSd)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            bearing = 0.0f;
            bearingSd = 0.0f;
            return;
        }
        var properties = slot_checked(unicharId, "get_bearing_stats").properties;
        bearing = properties.bearing;
        bearingSd = properties.bearing_sd;
    }

    // unicharset.h: UNICHARSET::set_bearing_stats.
    public void set_bearing_stats(int unicharId, float bearing, float bearingSd)
    {
        var properties = slot_checked(unicharId, "set_bearing_stats").properties;
        properties.bearing = bearing;
        properties.bearing_sd = bearingSd;
    }

    // unicharset.h: UNICHARSET::get_advance_stats.
    public void get_advance_stats(int unicharId, out float advance, out float advanceSd)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            advance = 0;
            advanceSd = 0;
            return;
        }
        var properties = slot_checked(unicharId, "get_advance_stats").properties;
        advance = properties.advance;
        advanceSd = properties.advance_sd;
    }

    // unicharset.h: UNICHARSET::set_advance_stats.
    public void set_advance_stats(int unicharId, float advance, float advanceSd)
    {
        var properties = slot_checked(unicharId, "set_advance_stats").properties;
        properties.advance = advance;
        properties.advance_sd = advanceSd;
    }

    // unicharset.h: UNICHARSET::PropertiesIncomplete.
    public bool PropertiesIncomplete(int unicharId)
    {
        return slot_checked(unicharId, "PropertiesIncomplete").properties.AnyRangeEmpty();
    }

    // unicharset.h: UNICHARSET::IsSpaceDelimited.
    public bool IsSpaceDelimited(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return true;
        }
        var scriptId = get_script(unicharId);
        if (scriptId == null_sid_)
        {
            return true;
        }
        return scriptId != han_sid_ && scriptId != thai_sid_ && scriptId != hangul_sid_ && scriptId != hiragana_sid_ && scriptId != katakana_sid_;
    }

    // unicharset.h: UNICHARSET::get_script(int).
    public int get_script(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return null_sid_;
        }
        return slot_checked(unicharId, "get_script").properties.script_id;
    }

    // unicharset.h: UNICHARSET::get_other_case.
    public int get_other_case(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        return slot_checked(unicharId, "get_other_case").properties.other_case;
    }

    // unicharset.h: UNICHARSET::get_direction.
    public Direction get_direction(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return Direction.U_OTHER_NEUTRAL;
        }
        return slot_checked(unicharId, "get_direction").properties.direction;
    }

    // unicharset.h: UNICHARSET::get_mirror.
    public int get_mirror(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        return slot_checked(unicharId, "get_mirror").properties.mirror;
    }

    // unicharset.h: UNICHARSET::to_lower.
    public int to_lower(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        var properties = slot_checked(unicharId, "to_lower").properties;
        if (properties.islower)
        {
            return unicharId;
        }
        return properties.other_case;
    }

    // unicharset.h: UNICHARSET::to_upper.
    public int to_upper(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        var properties = slot_checked(unicharId, "to_upper").properties;
        if (properties.isupper)
        {
            return unicharId;
        }
        return properties.other_case;
    }

    // unicharset.h: UNICHARSET::has_special_codes.
    public bool has_special_codes()
    {
        if (!contains_unichar_id((int)SpecialUnicharCodes.UNICHAR_BROKEN))
        {
            return false;
        }
        if (get_fragment((int)SpecialUnicharCodes.UNICHAR_BROKEN) == null)
        {
            return false;
        }
        return id_to_unichar((int)SpecialUnicharCodes.UNICHAR_BROKEN).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(kSpecialUnicharCodes[(int)SpecialUnicharCodes.UNICHAR_BROKEN]));
    }

    // unicharset.h: UNICHARSET::get_fragment(int).
    public CHAR_FRAGMENT? get_fragment(int unicharId)
    {
        if (unicharId == UNICHAR.INVALID_UNICHAR_ID)
        {
            return null;
        }
        return slot_checked(unicharId, "get_fragment").properties.fragment;
    }

    // unicharset.h: UNICHARSET::get_fragment(const char*). Upstream passes
    // false (length 0) to ids.contains here, so this overload always
    // returns null. Kept exactly as upstream; LSTM callers use the id
    // overload above.
    public CHAR_FRAGMENT? get_fragment(ReadOnlySpan<byte> unicharRepr)
    {
        if (unicharRepr.IsEmpty || unicharRepr[0] == 0 || !ids.contains(unicharRepr, 0))
        {
            return null;
        }
        return get_fragment(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_fragment above.
    public CHAR_FRAGMENT? get_fragment(string unicharRepr)
    {
        return get_fragment(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_normed_unichar.
    public byte[] get_normed_unichar(int unicharId)
    {
        if (unicharId == (int)SpecialUnicharCodes.UNICHAR_SPACE)
        {
            return new byte[] { (byte)' ' };
        }
        return (byte[])slot_checked(unicharId, "get_normed_unichar").properties.normed.Clone();
    }

    // unicharset.h: UNICHARSET::normed_ids.
    public IReadOnlyList<int> normed_ids(int unicharId)
    {
        return slot_checked(unicharId, "normed_ids").properties.normed_ids;
    }

    // unicharset.h: UNICHARSET::get_script(const char*).
    public int get_script(ReadOnlySpan<byte> unicharRepr)
    {
        return get_script(unichar_to_id(unicharRepr));
    }

    // Managed convenience for get_script above.
    public int get_script(string unicharRepr)
    {
        return get_script(StringBytes(unicharRepr).AsSpan());
    }

    // unicharset.h: UNICHARSET::get_script(const char*, int).
    public int get_script(ReadOnlySpan<byte> unicharRepr, int length)
    {
        return get_script(unichar_to_id(unicharRepr, length));
    }

    // unicharset.h: UNICHARSET::get_script_table_size.
    public int get_script_table_size()
    {
        return script_table.Count;
    }

    // unicharset.h: UNICHARSET::get_script_from_script_id.
    public string get_script_from_script_id(int id)
    {
        if (id >= script_table.Count || id < 0)
        {
            return null_script;
        }
        return script_table[id];
    }

    // unicharset.h: UNICHARSET::null_sid.
    public int null_sid()
    {
        return null_sid_;
    }

    // unicharset.h: UNICHARSET::common_sid.
    public int common_sid()
    {
        return common_sid_;
    }

    // unicharset.h: UNICHARSET::latin_sid.
    public int latin_sid()
    {
        return latin_sid_;
    }

    // unicharset.h: UNICHARSET::cyrillic_sid.
    public int cyrillic_sid()
    {
        return cyrillic_sid_;
    }

    // unicharset.h: UNICHARSET::greek_sid.
    public int greek_sid()
    {
        return greek_sid_;
    }

    // unicharset.h: UNICHARSET::han_sid.
    public int han_sid()
    {
        return han_sid_;
    }

    // unicharset.h: UNICHARSET::hiragana_sid.
    public int hiragana_sid()
    {
        return hiragana_sid_;
    }

    // unicharset.h: UNICHARSET::katakana_sid.
    public int katakana_sid()
    {
        return katakana_sid_;
    }

    // unicharset.h: UNICHARSET::thai_sid.
    public int thai_sid()
    {
        return thai_sid_;
    }

    // unicharset.h: UNICHARSET::hangul_sid.
    public int hangul_sid()
    {
        return hangul_sid_;
    }

    // unicharset.h: UNICHARSET::default_sid.
    public int default_sid()
    {
        return default_sid_;
    }

    // unicharset.h: UNICHARSET::script_has_upper_lower.
    public bool script_has_upper_lower()
    {
        return script_has_upper_lower_;
    }

    // unicharset.h: UNICHARSET::script_has_xheight.
    public bool script_has_xheight()
    {
        return script_has_xheight_;
    }

    // Byte length of a C string in a span: up to the first NUL byte.
    private static int CStrLength(ReadOnlySpan<byte> data)
    {
        var length = 0;
        while (length < data.Length && data[length] != 0)
        {
            length++;
        }
        return length;
    }

    // C string view of a span: up to the first NUL byte.
    private static ReadOnlySpan<byte> CStr(ReadOnlySpan<byte> data)
    {
        return data.Slice(0, CStrLength(data));
    }

    // UTF-8 bytes of a managed string, with null treated as empty. Upstream
    // would dereference a null char pointer in the callers that use this.
    private static byte[] StringBytes(string? value)
    {
        return Encoding.UTF8.GetBytes(value ?? string.Empty);
    }

    // Concatenation of two byte strings for GetStrProperties normed building.
    private static byte[] ConcatBytes(byte[] left, byte[] right)
    {
        if (left.Length == 0)
        {
            return (byte[])right.Clone();
        }
        if (right.Length == 0)
        {
            return (byte[])left.Clone();
        }
        var result = new byte[left.Length + right.Length];
        left.CopyTo(result, 0);
        right.CopyTo(result, left.Length);
        return result;
    }

    // Classic locale whitespace for the load parser and sscanf.
    private static bool IsSpaceByte(byte value)
    {
        return value == (byte)' ' || value == (byte)'\t' || value == (byte)'\n' || value == (byte)'\v' || value == (byte)'\f' || value == (byte)'\r';
    }

    // Decimal digit test for the load parser.
    private static bool IsDigitByte(byte value)
    {
        return value >= (byte)'0' && value <= (byte)'9';
    }

    // Hex digit test for the load parser.
    private static bool IsHexDigitByte(byte value)
    {
        return (value >= (byte)'0' && value <= (byte)'9') || (value >= (byte)'a' && value <= (byte)'f') || (value >= (byte)'A' && value <= (byte)'F');
    }

    // Hex digit value for the load parser.
    private static int HexValueByte(byte value)
    {
        if (value >= (byte)'0' && value <= (byte)'9')
        {
            return value - (byte)'0';
        }
        if (value >= (byte)'a' && value <= (byte)'f')
        {
            return value - (byte)'a' + 10;
        }
        return value - (byte)'A' + 10;
    }
}
