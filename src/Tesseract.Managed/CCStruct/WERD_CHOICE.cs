// Port of Tesseract 5.5.5 src/ccstruct/ratngs.h and src/ccstruct/ratngs.cpp: WERD_CHOICE and
// WERD_CHOICE_LIST. BLOB_CHOICE is in BLOB_CHOICE.cs, PermuterType, ScriptPos and the free
// functions are in Ratngs.cs.
//
// Not ported, and why:
// - WERD_CHOICE::DisplaySegmentation: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - The debug output of SetScriptPositions and ScriptPositionOf (the debug and print_debug
//   parameters are accepted and ignored): debug printing only, no result depends on it.
// - The move constructor and move assignment, the destructor: managed objects are references.
// print, print_state and debug_string are ported because Trie calls them.
//
// Notes on fidelity:
// - The arrays unichar_ids_, script_pos_, state_ and certainties_ have reserved_ entries like the
//   upstream vectors. unichar_ids() returns a view of the first length() entries: upstream
//   returns the whole vector, whose entries beyond length() are never read by a caller.
// - WERD_CHOICE_LIST is an ELIST upstream: IntrusiveForwardList here. The copy constructor starts
//   with an empty link, operator= leaves the link alone (WERD_CHOICE::operator= does not call
//   the base class).
// - SetScriptPositions takes the TWERD (blobs.h). Only the blob count and the bounding box of a
//   blob are read, exactly like upstream.
// - strings that upstream handles as C strings (const char *) are byte spans that end at the
//   first NUL byte.

using System;
using System.Collections.Generic;
using System.Text;
using Tesseract.CCUtil;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.CCStruct;

/// <summary>A word as a sequence of unichar ids with ratings, certainties and segmentation state.</summary>
internal sealed class WERD_CHOICE : IntrusiveForwardList<WERD_CHOICE>.Link
{
    // ratngs.cpp: WERD_CHOICE::kBadRating.
    internal const float kBadRating = 100000.0f;

    // ratngs.cpp: WERD_CHOICE::kBadCertainty. Worst-case (most negative) certainty, mirroring
    // kBadRating (highest rating). A deliberately finite value so that it can be summed and
    // scaled without overflowing to -inf.
    internal const float kBadCertainty = -100000.0f;

    // ratngs.cpp: kMinSubscriptOffset. Min offset in baseline-normalized coords to make a
    // character a subscript.
    private const int kMinSubscriptOffset = 20;

    // ratngs.cpp: kMinSuperscriptOffset. Min offset in baseline-normalized coords to make a
    // character a superscript.
    private const int kMinSuperscriptOffset = 20;

    // ratngs.cpp: kMaxDropCapBottom. Max y of bottom of a drop-cap blob.
    private const int kMaxDropCapBottom = -128;

    // normalis.h: kBlnBaselineOffset. Offset for baseline normalization.
    private const int kBlnBaselineOffset = DENORM.kBlnBaselineOffset;

    // ratngs.cpp: kPermuterTypeNames.
    private static readonly string[] kPermuterTypeNames =
    {
        "None", // 0
        "Punctuation", // 1
        "Top Choice", // 2
        "Top Lower Case", // 3
        "Top Upper Case", // 4
        "Ngram", // 5
        "Number", // 6
        "User Pattern", // 7
        "System Dictionary", // 8
        "Document Dictionary", // 9
        "User Dictionary", // 10
        "Frequent Words Dictionary", // 11
        "Compound" // 12
    };

    private UNICHARSET unicharset_;
    // unichar_ids_ is an array of classifier "results" that make up a word. For each
    // unichar_ids_[i], script_pos_[i] has the sub/super/normal position of each unichar_id.
    // state_[i] indicates the number of blobs in WERD_RES::chopped_word that were put together to
    // make the classification results in the ith position in unichar_ids_, and certainties_[i] is
    // the certainty of the choice that was used in this word.
    private int[] unichar_ids_ = Array.Empty<int>(); // unichar ids that represent the text of the word
    private ScriptPos[] script_pos_ = Array.Empty<ScriptPos>(); // Normal/Sub/Superscript of each unichar.
    private int[] state_ = Array.Empty<int>(); // Number of blobs in each unichar.
    private float[] certainties_ = Array.Empty<float>(); // Certainty of each unichar.
    private uint reserved_; // size of the above arrays
    private uint length_; // word length
    // Factor that was used to adjust the rating.
    private float adjust_factor_;
    // Rating is the sum of the ratings of the individual blobs in the word.
    private float rating_; // size related
    // certainty is the min (worst) certainty of the individual blobs in the word.
    private float certainty_; // absolute
    // xheight computed from the result, or 0 if inconsistent.
    private float min_x_height_;
    private float max_x_height_;
    private byte permuter_; // permuter code

    // Normally, the ratings_ matrix represents the recognition results in order from
    // left-to-right. However, some engines (say Cube) may return recognition results in the order
    // of the script's major reading direction (for Arabic, that is right-to-left).
    private bool unichars_in_script_order_;
    // True if NoDangerousAmbig found an ambiguity.
    private bool dangerous_ambig_found_;

    // The following variables are populated and passed by reference any time unichar_string() or
    // unichar_lengths() are called.
    private byte[] unichar_string_ = Array.Empty<byte>();
    private byte[] unichar_lengths_ = Array.Empty<byte>();

    // ratngs.cpp: WERD_CHOICE::permuter_name(uint8_t).
    internal static string permuter_name(byte permuter)
    {
        return kPermuterTypeNames[permuter];
    }

    // ratngs.h: WERD_CHOICE::WERD_CHOICE(const UNICHARSET *unicharset).
    internal WERD_CHOICE(UNICHARSET unicharset)
    {
        unicharset_ = unicharset;
        init(8);
    }

    // ratngs.h: WERD_CHOICE::WERD_CHOICE(const UNICHARSET *unicharset, int reserved).
    internal WERD_CHOICE(UNICHARSET unicharset, int reserved)
    {
        unicharset_ = unicharset;
        init((uint)reserved);
    }

    // ratngs.h: WERD_CHOICE::WERD_CHOICE(const char *src_string, const char *src_lengths,
    // float src_rating, float src_certainty, uint8_t src_permuter, const UNICHARSET &unicharset).
    // src_lengths may be null: the unichars in src_string are then all of length 1.
    internal WERD_CHOICE(ReadOnlySpan<byte> src_string, byte[]? src_lengths, float src_rating,
                         float src_certainty, byte src_permuter, UNICHARSET unicharset)
    {
        unicharset_ = unicharset;
        init(src_string, src_lengths, src_rating, src_certainty, src_permuter);
    }

    // ratngs.cpp: WERD_CHOICE::WERD_CHOICE(const char *src_string, const UNICHARSET &unicharset).
    // Constructor to build a WERD_CHOICE from the given string. src_string is a UTF-8 string that
    // ends at the first NUL byte, like a C string.
    internal WERD_CHOICE(ReadOnlySpan<byte> src_string, UNICHARSET unicharset)
    {
        unicharset_ = unicharset;
        var encoding = new List<int>();
        var lengths = new List<byte>();
        byte[] cleaned = UNICHARSET.CleanupString(src_string.Slice(0, CStrLen(src_string)));
        if (unicharset.encode_string(cleaned, true, encoding, lengths, out _))
        {
            // lengths.push_back('\0'); std::string src_lengths = &lengths[0];
            byte[] src_lengths = lengths.ToArray();
            init(cleaned, src_lengths, 0.0f, 0.0f, (byte)PermuterType.NO_PERM);
        }
        else
        {
            // There must have been an invalid unichar in the string.
            init(8);
            make_bad();
        }
    }

    // Managed convenience for the constructor above.
    internal WERD_CHOICE(string src_string, UNICHARSET unicharset)
        : this(Encoding.UTF8.GetBytes(src_string), unicharset)
    {
    }

    // ratngs.h: WERD_CHOICE::WERD_CHOICE(const WERD_CHOICE &word).
    internal WERD_CHOICE(WERD_CHOICE word)
    {
        unicharset_ = word.unicharset_;
        init(word.length());
        operator_assign(word);
    }

    // The length of a C string in a byte span: the index of the first NUL byte, or the length.
    private static int CStrLen(ReadOnlySpan<byte> text)
    {
        int index = text.IndexOf((byte)0);
        return index < 0 ? text.Length : index;
    }

    // ratngs.h: WERD_CHOICE::unicharset.
    internal UNICHARSET unicharset()
    {
        return unicharset_;
    }

    // ratngs.h: WERD_CHOICE::empty.
    internal bool empty()
    {
        return length_ == 0;
    }

    // ratngs.h: WERD_CHOICE::length.
    internal uint length()
    {
        return length_;
    }

    // ratngs.h: WERD_CHOICE::adjust_factor.
    internal float adjust_factor()
    {
        return adjust_factor_;
    }

    // ratngs.h: WERD_CHOICE::set_adjust_factor.
    internal void set_adjust_factor(float factor)
    {
        adjust_factor_ = factor;
    }

    // ratngs.h: WERD_CHOICE::unichar_ids. A view of the first length() entries.
    internal IReadOnlyList<int> unichar_ids()
    {
        return new ArraySegment<int>(unichar_ids_, 0, (int)length_);
    }

    // ratngs.h: WERD_CHOICE::unichar_id.
    internal int unichar_id(uint index)
    {
        System.Diagnostics.Debug.Assert(index < length_);
        return unichar_ids_[index];
    }

    // ratngs.h: WERD_CHOICE::state.
    internal uint state(uint index)
    {
        return (uint)state_[index];
    }

    // ratngs.h: WERD_CHOICE::BlobPosition.
    internal ScriptPos BlobPosition(uint index)
    {
        if (index >= length_)
        {
            return ScriptPos.SP_NORMAL;
        }
        return script_pos_[index];
    }

    // ratngs.h: WERD_CHOICE::rating.
    internal float rating()
    {
        return rating_;
    }

    // ratngs.h: WERD_CHOICE::certainty().
    internal float certainty()
    {
        return certainty_;
    }

    // ratngs.h: WERD_CHOICE::certainty(unsigned index).
    internal float certainty(uint index)
    {
        return certainties_[index];
    }

    // ratngs.h: WERD_CHOICE::min_x_height.
    internal float min_x_height()
    {
        return min_x_height_;
    }

    // ratngs.h: WERD_CHOICE::max_x_height.
    internal float max_x_height()
    {
        return max_x_height_;
    }

    // ratngs.h: WERD_CHOICE::set_x_heights.
    internal void set_x_heights(float min_height, float max_height)
    {
        min_x_height_ = min_height;
        max_x_height_ = max_height;
    }

    // ratngs.h: WERD_CHOICE::permuter.
    internal byte permuter()
    {
        return permuter_;
    }

    // ratngs.cpp: WERD_CHOICE::permuter_name() const.
    internal string permuter_name()
    {
        return kPermuterTypeNames[permuter_];
    }

    // ratngs.cpp: WERD_CHOICE::blob_choices. Returns the BLOB_CHOICE_LIST corresponding to the
    // given index in the word, taken from the appropriate cell in the ratings MATRIX. The list
    // belongs to the matrix.
    internal BLOB_CHOICE_LIST blob_choices(uint index, MATRIX ratings)
    {
        MATRIX_COORD coord = MatrixCoord(index);
        BLOB_CHOICE_LIST? result = ratings.get(coord.col, coord.row);
        if (result == null)
        {
            result = new BLOB_CHOICE_LIST();
            ratings.put(coord.col, coord.row, result);
        }
        return result;
    }

    // ratngs.cpp: WERD_CHOICE::MatrixCoord. Returns the MATRIX_COORD corresponding to the
    // location in the ratings MATRIX for the given index into the word.
    internal MATRIX_COORD MatrixCoord(uint index)
    {
        int col = 0;
        for (uint i = 0; i < index; ++i)
        {
            col += state_[i];
        }
        int row = col + state_[index] - 1;
        return new MATRIX_COORD(col, row);
    }

    // ratngs.h: WERD_CHOICE::set_unichar_id(UNICHAR_ID, unsigned).
    internal void set_unichar_id(int unichar_id, uint index)
    {
        System.Diagnostics.Debug.Assert(index < length_);
        unichar_ids_[index] = unichar_id;
    }

    // ratngs.h: WERD_CHOICE::dangerous_ambig_found.
    internal bool dangerous_ambig_found()
    {
        return dangerous_ambig_found_;
    }

    // ratngs.h: WERD_CHOICE::set_dangerous_ambig_found_.
    internal void set_dangerous_ambig_found_(bool value)
    {
        dangerous_ambig_found_ = value;
    }

    // ratngs.h: WERD_CHOICE::set_rating.
    internal void set_rating(float new_val)
    {
        rating_ = new_val;
    }

    // ratngs.h: WERD_CHOICE::set_certainty.
    internal void set_certainty(float new_val)
    {
        certainty_ = new_val;
    }

    // ratngs.h: WERD_CHOICE::set_permuter.
    internal void set_permuter(byte perm)
    {
        permuter_ = perm;
    }

    // ratngs.h: WERD_CHOICE::set_length. Note: this function should only be used if all the
    // fields are populated manually with set_* functions (rather than (copy)constructors and
    // append_* functions).
    internal void set_length(uint len)
    {
        if (reserved_ < len)
        {
            throw new TessErrorException("WERD_CHOICE.set_length: ASSERT_HOST(reserved_ >= len) failed.");
        }
        length_ = len;
    }

    // ratngs.h: WERD_CHOICE::double_the_size. Make more space in unichar_id_ and
    // fragment_lengths_ arrays.
    internal void double_the_size()
    {
        if (reserved_ > 0)
        {
            reserved_ *= 2;
        }
        else
        {
            reserved_ = 1;
        }
        Resize(reserved_);
    }

    // vector::resize of the four arrays: new entries are value-initialized.
    private void Resize(uint size)
    {
        Array.Resize(ref unichar_ids_, (int)size);
        Array.Resize(ref script_pos_, (int)size);
        Array.Resize(ref state_, (int)size);
        Array.Resize(ref certainties_, (int)size);
    }

    // ratngs.h: WERD_CHOICE::init(unsigned reserved). Initializes WERD_CHOICE - reserves length
    // slots in unichar_ids_ and fragment_length_ arrays. Sets other values to default (blank)
    // values.
    internal void init(uint reserved)
    {
        reserved_ = reserved;
        if (reserved > 0)
        {
            Resize(reserved);
        }
        else
        {
            unichar_ids_ = Array.Empty<int>();
            script_pos_ = Array.Empty<ScriptPos>();
            state_ = Array.Empty<int>();
            certainties_ = Array.Empty<float>();
        }
        length_ = 0;
        adjust_factor_ = 1.0f;
        rating_ = 0.0f;
        certainty_ = float.MaxValue;
        min_x_height_ = 0.0f;
        max_x_height_ = float.MaxValue;
        permuter_ = (byte)PermuterType.NO_PERM;
        unichars_in_script_order_ = false; // Tesseract is strict left-to-right.
        dangerous_ambig_found_ = false;
    }

    // ratngs.cpp: WERD_CHOICE::init(const char *src_string, const char *src_lengths, float
    // src_rating, float src_certainty, uint8_t src_permuter). Helper function to build a
    // WERD_CHOICE from the given string, fragment lengths, rating, certainty and permuter.
    // src_lengths could be null, in which case the unichars in src_string are assumed to all be
    // of length 1. Both strings end at the first NUL byte.
    internal void init(ReadOnlySpan<byte> src_string, byte[]? src_lengths, float src_rating,
                       float src_certainty, byte src_permuter)
    {
        int src_string_len = CStrLen(src_string);
        if (src_string_len == 0)
        {
            init(8);
        }
        else
        {
            init((uint)(src_lengths != null ? CStrLen(src_lengths) : src_string_len));
            length_ = reserved_;
            int offset = 0;
            for (uint i = 0; i < length_; ++i)
            {
                int unichar_length = src_lengths != null ? (sbyte)src_lengths[i] : 1;
                unichar_ids_[i] = unicharset_.unichar_to_id(src_string.Slice(Math.Min(offset, src_string.Length)),
                                                            unichar_length);
                state_[i] = 1;
                certainties_[i] = src_certainty;
                offset += unichar_length;
            }
        }
        adjust_factor_ = 1.0f;
        rating_ = src_rating;
        certainty_ = src_certainty;
        permuter_ = src_permuter;
        dangerous_ambig_found_ = false;
    }

    // ratngs.h: WERD_CHOICE::make_bad. Sets the fields in this choice to be default (bad) values.
    internal void make_bad()
    {
        length_ = 0;
        rating_ = kBadRating;
        certainty_ = kBadCertainty;
    }

    // ratngs.h: WERD_CHOICE::append_unichar_id_space_allocated. This function assumes that there
    // is enough space reserved in the WERD_CHOICE for adding another unichar. This is an
    // efficient alternative to append_unichar_id().
    internal void append_unichar_id_space_allocated(int unichar_id, int blob_count, float rating,
                                                    float certainty)
    {
        System.Diagnostics.Debug.Assert(reserved_ > length_);
        length_++;
        set_unichar_id(unichar_id, blob_count, rating, certainty, length_ - 1);
    }

    // ratngs.cpp: WERD_CHOICE::append_unichar_id. Make sure there is enough space in the word
    // for the new unichar id and call append_unichar_id_space_allocated().
    internal void append_unichar_id(int unichar_id, int blob_count, float rating, float certainty)
    {
        if (length_ == reserved_)
        {
            double_the_size();
        }
        append_unichar_id_space_allocated(unichar_id, blob_count, rating, certainty);
    }

    // ratngs.h: WERD_CHOICE::set_unichar_id(UNICHAR_ID, int, float, float, unsigned).
    internal void set_unichar_id(int unichar_id, int blob_count, float rating, float certainty,
                                 uint index)
    {
        System.Diagnostics.Debug.Assert(index < length_);
        unichar_ids_[index] = unichar_id;
        state_[index] = blob_count;
        certainties_[index] = certainty;
        script_pos_[index] = ScriptPos.SP_NORMAL;
        rating_ += rating;
        if (certainty < certainty_)
        {
            certainty_ = certainty;
        }
    }

    // ratngs.cpp: WERD_CHOICE::set_blob_choice. Sets the entries for the given index from the
    // BLOB_CHOICE, assuming unit fragment lengths, but setting the state for this index to
    // blob_count.
    internal void set_blob_choice(uint index, int blob_count, BLOB_CHOICE blob_choice)
    {
        unichar_ids_[index] = blob_choice.unichar_id();
        script_pos_[index] = ScriptPos.SP_NORMAL;
        state_[index] = blob_count;
        certainties_[index] = blob_choice.certainty();
    }

    // ratngs.cpp: WERD_CHOICE::contains_unichar_id. Returns true if unichar_ids_ contain the
    // given unichar_id, false otherwise.
    internal bool contains_unichar_id(int unichar_id)
    {
        for (uint i = 0; i < length_; ++i)
        {
            if (unichar_ids_[i] == unichar_id)
            {
                return true;
            }
        }
        return false;
    }

    // ratngs.cpp: WERD_CHOICE::remove_unichar_ids. Removes num unichar ids starting from index
    // start from unichar_ids_ and updates length_ and fragment_lengths_ to reflect this change.
    // Note: this function does not modify rating_ and certainty_.
    internal void remove_unichar_ids(uint start, int num)
    {
        unchecked
        {
            if ((uint)(start + (uint)num) > length_)
            {
                throw new TessErrorException("WERD_CHOICE.remove_unichar_ids: ASSERT_HOST(start + num <= length_) failed.");
            }
            // Accumulate the states to account for the merged blobs.
            for (int i = 0; i < num; ++i)
            {
                if (start > 0)
                {
                    state_[start - 1] += state_[start + i];
                }
                else if ((uint)(start + (uint)num) < length_)
                {
                    state_[start + num] += state_[start + i];
                }
            }
            for (uint i = start; (uint)(i + (uint)num) < length_; ++i)
            {
                unichar_ids_[i] = unichar_ids_[i + num];
                script_pos_[i] = script_pos_[i + num];
                state_[i] = state_[i + num];
                certainties_[i] = certainties_[i + num];
            }
            length_ -= (uint)num;
        }
    }

    // ratngs.h: WERD_CHOICE::remove_last_unichar_id.
    internal void remove_last_unichar_id()
    {
        unchecked
        {
            --length_;
        }
    }

    // ratngs.h: WERD_CHOICE::remove_unichar_id.
    internal void remove_unichar_id(uint index)
    {
        remove_unichar_ids(index, 1);
    }

    // ratngs.cpp: WERD_CHOICE::has_rtl_unichar_id. Returns true if unichar_ids contain at least
    // one "strongly" RTL unichar.
    internal bool has_rtl_unichar_id()
    {
        for (uint i = 0; i < length_; ++i)
        {
            UNICHARSET.Direction dir = unicharset_.get_direction(unichar_ids_[i]);
            if (dir == UNICHARSET.Direction.U_RIGHT_TO_LEFT || dir == UNICHARSET.Direction.U_RIGHT_TO_LEFT_ARABIC)
            {
                return true;
            }
        }
        return false;
    }

    // ratngs.cpp: WERD_CHOICE::reverse_and_mirror_unichar_ids. Reverses and mirrors unichars in
    // unichar_ids.
    internal void reverse_and_mirror_unichar_ids()
    {
        for (uint i = 0; i < length_ / 2; ++i)
        {
            int tmp_id = unichar_ids_[i];
            unichar_ids_[i] = unicharset_.get_mirror(unichar_ids_[length_ - 1 - i]);
            unichar_ids_[length_ - 1 - i] = unicharset_.get_mirror(tmp_id);
        }
        if (length_ % 2 != 0)
        {
            unichar_ids_[length_ / 2] = unicharset_.get_mirror(unichar_ids_[length_ / 2]);
        }
    }

    // ratngs.cpp: WERD_CHOICE::punct_stripped. Returns the half-open interval of unichar_id
    // indices [start, end) which enclose the core portion of this word -- the part after
    // stripping punctuation from the left and right.
    internal void punct_stripped(out uint start, out uint end)
    {
        start = 0;
        end = length();
        while (start < length() && unicharset().get_ispunctuation(unichar_id(start)))
        {
            start++;
        }
        while (end > start && unicharset().get_ispunctuation(unichar_id(end - 1)))
        {
            end--;
        }
    }

    // ratngs.cpp: WERD_CHOICE::GetNonSuperscriptSpan. Returns the indices [start, end)
    // containing the core of the word, stripped of any superscript digits on either side (i.e.,
    // the non-footnote part of the word). There is no guarantee that the output range is
    // non-empty.
    internal void GetNonSuperscriptSpan(out int pstart, out int pend)
    {
        int end = (int)length();
        while (end > 0 && unicharset_.get_isdigit(unichar_ids_[end - 1]) &&
               BlobPosition((uint)(end - 1)) == ScriptPos.SP_SUPERSCRIPT)
        {
            end--;
        }
        int start = 0;
        while (start < end && unicharset_.get_isdigit(unichar_ids_[start]) &&
               BlobPosition((uint)start) == ScriptPos.SP_SUPERSCRIPT)
        {
            start++;
        }
        pstart = start;
        pend = end;
    }

    // ratngs.cpp: WERD_CHOICE::shallow_copy. Returns a copy of this WERD_CHOICE with the choices
    // [start, end). The result is useful only for checking against a dictionary.
    internal WERD_CHOICE shallow_copy(uint start, uint end)
    {
        if (start > length_)
        {
            throw new TessErrorException("WERD_CHOICE.shallow_copy: ASSERT_HOST(start <= length_) failed.");
        }
        if (end > length_)
        {
            throw new TessErrorException("WERD_CHOICE.shallow_copy: ASSERT_HOST(end <= length_) failed.");
        }
        if (end < start)
        {
            end = start;
        }
        var retval = new WERD_CHOICE(unicharset_, (int)(end - start));
        for (uint i = start; i < end; i++)
        {
            retval.append_unichar_id_space_allocated(unichar_ids_[i], state_[i], 0.0f, certainties_[i]);
        }
        return retval;
    }

    // ratngs.cpp: WERD_CHOICE::string_and_lengths. Populates the given word_str with unichars
    // from unichar_ids and word_lengths_str with the corresponding unichar lengths. Returns the
    // UTF-8 bytes of the word; the lengths of the unichars (one byte each upstream) are returned
    // when requested.
    internal byte[] string_and_lengths(List<byte>? word_lengths_str)
    {
        var word_str = new List<byte>();
        word_lengths_str?.Clear();
        for (uint i = 0; i < length_; ++i)
        {
            byte[] ch = unicharset_.id_to_unichar_ext(unichar_ids_[i]);
            int ch_length = CStrLen(ch);
            for (int j = 0; j < ch_length; ++j)
            {
                word_str.Add(ch[j]);
            }
            word_lengths_str?.Add((byte)ch_length);
        }
        return word_str.ToArray();
    }

    // ratngs.h: WERD_CHOICE::debug_string.
    internal string debug_string()
    {
        var word_str = new StringBuilder();
        for (uint i = 0; i < length_; ++i)
        {
            word_str.Append(Encoding.UTF8.GetString(unicharset_.debug_str(unichar_ids_[i])));
            word_str.Append(' ');
        }
        return word_str.ToString();
    }

    // ratngs.h: WERD_CHOICE::ContainsAnyNonSpaceDelimited. Returns true if any unichar_id in the
    // word is a non-space-delimited char.
    internal bool ContainsAnyNonSpaceDelimited()
    {
        for (uint i = 0; i < length_; ++i)
        {
            if (!unicharset_.IsSpaceDelimited(unichar_ids_[i]))
            {
                return true;
            }
        }
        return false;
    }

    // ratngs.h: WERD_CHOICE::IsAllSpaces. Returns true if the word is all spaces.
    internal bool IsAllSpaces()
    {
        for (uint i = 0; i < length_; ++i)
        {
            if (unichar_ids_[i] != (int)SpecialUnicharCodes.UNICHAR_SPACE)
            {
                return false;
            }
        }
        return true;
    }

    // ratngs.h: WERD_CHOICE::set_unichars_in_script_order. Call this to override the default
    // (strict left to right graphemes) with the fact that some engine produces a "reading order"
    // set of Graphemes for each word.
    internal bool set_unichars_in_script_order(bool in_script_order)
    {
        unichars_in_script_order_ = in_script_order;
        return unichars_in_script_order_;
    }

    // ratngs.h: WERD_CHOICE::unichars_in_script_order.
    internal bool unichars_in_script_order()
    {
        return unichars_in_script_order_;
    }

    // ratngs.h: WERD_CHOICE::unichar_string. Returns a UTF-8 string equivalent to the current
    // choice of UNICHAR IDs.
    internal byte[] unichar_string()
    {
        var lengths = new List<byte>();
        unichar_string_ = string_and_lengths(lengths);
        unichar_lengths_ = lengths.ToArray();
        return unichar_string_;
    }

    // ratngs.h: WERD_CHOICE::unichar_lengths. Returns the lengths, one byte each, representing
    // the number of bytes required in the unichar_string for each UNICHAR_ID.
    internal byte[] unichar_lengths()
    {
        var lengths = new List<byte>();
        unichar_string_ = string_and_lengths(lengths);
        unichar_lengths_ = lengths.ToArray();
        return unichar_lengths_;
    }

    // ratngs.cpp: WERD_CHOICE::SetScriptPositions. Sets up the script_pos_ member using the
    // blobs_list to get the bln bounding boxes, *this to get the unichars, and this->unicharset
    // to get the target positions. If small_caps is true, sub/super are not considered, but
    // dropcaps are.
    // NOTE: blobs_list should be the chopped_word blobs. (Fully segmented.) The debug output of
    // upstream is not ported.
    internal void SetScriptPositions(bool small_caps, TWERD word, int debug = 0)
    {
        // Initialize to normal.
        for (uint i = 0; i < length_; ++i)
        {
            script_pos_[i] = ScriptPos.SP_NORMAL;
        }
        if (word.NumBlobs() == 0 || word.NumBlobs() != TotalOfStates())
        {
            return;
        }

        var position_counts = new uint[4] { 0, 0, 0, 0 };

        int chunk_index = 0;
        for (uint blob_index = 0; blob_index < length_; ++blob_index, ++chunk_index)
        {
            int uni_id = unichar_id(blob_index);
            TBOX blob_box = word.blobs[chunk_index]!.bounding_box();
            if (state_.Length != 0)
            {
                for (int i = 1; i < state_[blob_index]; ++i)
                {
                    ++chunk_index;
                    blob_box += word.blobs[chunk_index]!.bounding_box();
                }
            }
            script_pos_[blob_index] = ScriptPositionOf(false, unicharset_, blob_box, uni_id);
            if (small_caps && script_pos_[blob_index] != ScriptPos.SP_DROPCAP)
            {
                script_pos_[blob_index] = ScriptPos.SP_NORMAL;
            }
            position_counts[(int)script_pos_[blob_index]]++;
        }
        // If almost everything looks like a superscript or subscript, we most likely just got
        // the baseline wrong.
        if (4 * position_counts[(int)ScriptPos.SP_SUBSCRIPT] > 3 * length_ ||
            4 * position_counts[(int)ScriptPos.SP_SUPERSCRIPT] > 3 * length_)
        {
            for (uint i = 0; i < length_; i++)
            {
                ScriptPos sp = script_pos_[i];
                if (sp == ScriptPos.SP_SUBSCRIPT || sp == ScriptPos.SP_SUPERSCRIPT)
                {
                    if (position_counts[(int)sp] == 0)
                    {
                        throw new TessErrorException("WERD_CHOICE.SetScriptPositions: ASSERT_HOST(position_counts[sp] > 0) failed.");
                    }
                    position_counts[(int)sp]--;
                    position_counts[(int)ScriptPos.SP_NORMAL]++;
                    script_pos_[i] = ScriptPos.SP_NORMAL;
                }
            }
        }
    }

    // ratngs.cpp: WERD_CHOICE::SetAllScriptPositions. Sets all the script_pos_ positions to the
    // given position.
    internal void SetAllScriptPositions(ScriptPos position)
    {
        for (uint i = 0; i < length_; ++i)
        {
            script_pos_[i] = position;
        }
    }

    // ratngs.cpp: WERD_CHOICE::ScriptPositionOf. The debug output of upstream is not ported.
    internal static ScriptPos ScriptPositionOf(bool print_debug, UNICHARSET unicharset, TBOX blob_box,
                                               int unichar_id)
    {
        ScriptPos retval = ScriptPos.SP_NORMAL;
        int top = blob_box.top();
        int bottom = blob_box.bottom();
        unicharset.get_top_bottom(unichar_id, out int min_bottom, out int max_bottom, out int min_top,
                                  out int max_top);

        int sub_thresh_top = min_top - kMinSubscriptOffset;
        int sub_thresh_bot = kBlnBaselineOffset - kMinSubscriptOffset;
        int sup_thresh_bot = max_bottom + kMinSuperscriptOffset;
        if (bottom <= kMaxDropCapBottom)
        {
            retval = ScriptPos.SP_DROPCAP;
        }
        else if (top < sub_thresh_top && bottom < sub_thresh_bot)
        {
            retval = ScriptPos.SP_SUBSCRIPT;
        }
        else if (bottom > sup_thresh_bot)
        {
            retval = ScriptPos.SP_SUPERSCRIPT;
        }
        return retval;
    }

    // ratngs.cpp: WERD_CHOICE::GetTopScriptID. Returns the "dominant" script ID for the word. By
    // "dominant", the script must account for at least half the characters. Otherwise, it
    // returns 0. Note that for Japanese, Hiragana and Katakana are simply treated as Han.
    internal int GetTopScriptID()
    {
        uint max_script = (uint)unicharset_.get_script_table_size();
        var sid = new uint[max_script];
        for (uint x = 0; x < length_; ++x)
        {
            int script_id = unicharset_.get_script(unichar_id(x));
            sid[script_id]++;
        }
        if (unicharset_.han_sid() != unicharset_.null_sid())
        {
            // Add the Hiragana & Katakana counts to Han and zero them out.
            if (unicharset_.hiragana_sid() != unicharset_.null_sid())
            {
                sid[unicharset_.han_sid()] += sid[unicharset_.hiragana_sid()];
                sid[unicharset_.hiragana_sid()] = 0;
            }
            if (unicharset_.katakana_sid() != unicharset_.null_sid())
            {
                sid[unicharset_.han_sid()] += sid[unicharset_.katakana_sid()];
                sid[unicharset_.katakana_sid()] = 0;
            }
        }
        // Note that high script ID overrides lower one on a tie, thus biasing towards non-Common
        // script (if sorted that way in unicharset file).
        uint max_sid = 0;
        for (uint x = 1; x < max_script; x++)
        {
            if (sid[x] >= sid[max_sid])
            {
                max_sid = x;
            }
        }
        if (sid[max_sid] < length_ / 2)
        {
            max_sid = (uint)unicharset_.null_sid();
        }
        return (int)max_sid;
    }

    // ratngs.cpp: WERD_CHOICE::UpdateStateForSplit. Fixes the state_ for a chop at the given
    // blob_position.
    internal void UpdateStateForSplit(int blob_position)
    {
        int total_chunks = 0;
        for (uint i = 0; i < length_; ++i)
        {
            total_chunks += state_[i];
            if (total_chunks > blob_position)
            {
                ++state_[i];
                return;
            }
        }
    }

    // ratngs.cpp: WERD_CHOICE::TotalOfStates. Returns the sum of all the state elements, being
    // the total number of blobs.
    internal uint TotalOfStates()
    {
        uint total_chunks = 0;
        for (uint i = 0; i < length_; ++i)
        {
            total_chunks += (uint)state_[i];
        }
        return total_chunks;
    }

    // ratngs.h: WERD_CHOICE::print().
    internal void print()
    {
        print("");
    }

    // ratngs.cpp: WERD_CHOICE::print. Print WERD_CHOICE to stdout (here: through TessLog).
    internal void print(string msg)
    {
        var text = new StringBuilder();
        text.Append(msg).Append(" : ");
        for (uint i = 0; i < length_; ++i)
        {
            text.Append(Encoding.UTF8.GetString(unicharset_.id_to_unichar(unichar_ids_[i])));
        }
        text.Append(" : R=").Append(GlibcPrintf.FormatG(rating_, 6));
        text.Append(", C=").Append(GlibcPrintf.FormatG(certainty_, 6));
        text.Append(", F=").Append(GlibcPrintf.FormatG(adjust_factor_, 6));
        text.Append(", Perm=").Append(permuter_.ToString(System.Globalization.CultureInfo.InvariantCulture));
        text.Append(", xht=[").Append(GlibcPrintf.FormatG(min_x_height_, 6));
        text.Append(',').Append(GlibcPrintf.FormatG(max_x_height_, 6));
        text.Append("], ambig=").Append(dangerous_ambig_found_ ? '1' : '0').Append('\n');
        text.Append("pos");
        for (uint i = 0; i < length_; ++i)
        {
            text.Append('\t').Append(Ratngs.ScriptPosToString(script_pos_[i]));
        }
        text.Append("\nstr");
        for (uint i = 0; i < length_; ++i)
        {
            text.Append('\t').Append(Encoding.UTF8.GetString(unicharset_.id_to_unichar(unichar_ids_[i])));
        }
        text.Append("\nstate:");
        for (uint i = 0; i < length_; ++i)
        {
            text.Append('\t').Append(state_[i].ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
        }
        text.Append("\nC");
        for (uint i = 0; i < length_; ++i)
        {
            text.Append('\t').Append(((double)certainties_[i]).ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
        }
        text.Append('\n');
        TessLog.TPrintf(text.ToString());
    }

    // ratngs.cpp: WERD_CHOICE::print_state. Prints the segmentation state with an introductory
    // message.
    internal void print_state(string msg)
    {
        var text = new StringBuilder();
        text.Append(msg);
        for (uint i = 0; i < length_; ++i)
        {
            text.Append(' ').Append(state_[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        text.Append('\n');
        TessLog.TPrintf(text.ToString());
    }

    // ratngs.cpp: WERD_CHOICE::operator+=. Cat a second word rating on the end of this current
    // one. The ratings are added and the confidence is the min. If the permuters are NOT the
    // same the permuter is set to COMPOUND_PERM.
    internal WERD_CHOICE operator_plus_assign(WERD_CHOICE second)
    {
        if (!ReferenceEquals(unicharset_, second.unicharset_))
        {
            throw new TessErrorException("WERD_CHOICE.operator+=: ASSERT_HOST(unicharset_ == second.unicharset_) failed.");
        }
        while (reserved_ < length_ + second.length())
        {
            double_the_size();
        }
        for (uint i = 0; i < second.length(); ++i)
        {
            unichar_ids_[length_ + i] = second.unichar_ids_[i];
            state_[length_ + i] = second.state_[i];
            certainties_[length_ + i] = second.certainties_[i];
            script_pos_[length_ + i] = second.BlobPosition(i);
        }
        length_ += second.length();
        if (second.adjust_factor_ > adjust_factor_)
        {
            adjust_factor_ = second.adjust_factor_;
        }
        rating_ += second.rating(); // add ratings
        if (second.certainty() < certainty_) // take min
        {
            certainty_ = second.certainty();
        }
        if (second.dangerous_ambig_found_)
        {
            dangerous_ambig_found_ = true;
        }
        if (permuter_ == (byte)PermuterType.NO_PERM)
        {
            permuter_ = second.permuter();
        }
        else if (second.permuter() != (byte)PermuterType.NO_PERM && second.permuter() != permuter_)
        {
            permuter_ = (byte)PermuterType.COMPOUND_PERM;
        }
        return this;
    }

    // ratngs.cpp: WERD_CHOICE::operator=. Allocate enough memory to hold a copy of source and
    // copy over all the information from source to this WERD_CHOICE.
    internal WERD_CHOICE operator_assign(WERD_CHOICE source)
    {
        while (reserved_ < source.length())
        {
            double_the_size();
        }

        unicharset_ = source.unicharset_;
        for (uint i = 0; i < source.length(); ++i)
        {
            unichar_ids_[i] = source.unichar_ids_[i];
            state_[i] = source.state_[i];
            certainties_[i] = source.certainties_[i];
            script_pos_[i] = source.BlobPosition(i);
        }
        length_ = source.length();
        adjust_factor_ = source.adjust_factor_;
        rating_ = source.rating();
        certainty_ = source.certainty();
        min_x_height_ = source.min_x_height();
        max_x_height_ = source.max_x_height();
        permuter_ = source.permuter();
        dangerous_ambig_found_ = source.dangerous_ambig_found_;
        return this;
    }
}
