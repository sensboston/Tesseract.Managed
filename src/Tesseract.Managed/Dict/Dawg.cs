// Port of Tesseract 5.5.5 src/dict/dawg.h and the Dawg part of src/dict/dawg.cpp: the abstract
// Dawg base class, NodeChild, DawgType, DawgPosition and DawgPositionVector. SquishedDawg is in
// SquishedDawg.cs and Trie in Trie.cs.
//
// Not ported (not called on the LSTM recognition path):
//   - Dawg::check_for_words and Dawg::match_words (with kWildcard): used only by the
//     wordlist2dawg training tool to verify a freshly written dawg.
//   - kDawgSuccessors: referenced only by Dict::init_active_dawgs, which M2.5 ports together
//     with Dict; it is added there.
// Differences forced by managed code: EDGE_ARRAY pointers become arrays and indices, and
// UNICHARSET and WERD_CHOICE strings are UTF-8 byte arrays.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Dict;

/// <summary>The kind of words that a dawg holds, from dawg.h.</summary>
internal enum DawgType
{
    DAWG_TYPE_PUNCTUATION,
    DAWG_TYPE_WORD,
    DAWG_TYPE_NUMBER,
    DAWG_TYPE_PATTERN,

    // Number of enum entries.
    DAWG_TYPE_COUNT
}

/// <summary>A unichar id and the edge that carries it, from dawg.h.</summary>
internal struct NodeChild
{
    internal int unichar_id;
    internal long edge_ref;

    // dawg.h: NodeChild(UNICHAR_ID id, EDGE_REF ref).
    internal NodeChild(int id, long reference)
    {
        unichar_id = id;
        edge_ref = reference;
    }

    // dawg.h: NodeChild().
    public NodeChild()
    {
        unichar_id = UNICHAR.INVALID_UNICHAR_ID;
        edge_ref = Dawg.NO_EDGE;
    }
}

/// <summary>
/// Abstract class (an interface) that declares methods needed by the various tesseract classes
/// to operate on SquishedDawg and Trie objects. It initializes all the edge masks and
/// implements simple accessors for each of the fields encoded in an EDGE_RECORD, and
/// word_in_dawg() (dawg.h: class Dawg).
/// </summary>
internal abstract class Dawg
{
    // dawg.h: NO_EDGE (static_cast<int64_t>(0xffffffffffffffffll)).
    internal const long NO_EDGE = -1L;

    // dawg.h: FORWARD_EDGE and BACKWARD_EDGE.
    internal const int FORWARD_EDGE = 0;
    internal const int BACKWARD_EDGE = 1;

    // dawg.h: MAX_NODE_EDGES_DISPLAY.
    internal const long MAX_NODE_EDGES_DISPLAY = 100;

    // dawg.h: MARKER_FLAG, DIRECTION_FLAG and WERD_END_FLAG.
    internal const ulong MARKER_FLAG = 1;
    internal const ulong DIRECTION_FLAG = 2;
    internal const ulong WERD_END_FLAG = 4;

    // dawg.h: LETTER_START_BIT and NUM_FLAG_BITS.
    internal const int LETTER_START_BIT = 0;
    internal const int NUM_FLAG_BITS = 3;

    /// <summary>Magic number to determine endianness when reading the Dawg from file.</summary>
    internal const short kDawgMagicNumber = 42;

    /// <summary>
    /// A special unichar id that indicates that any appropriate pattern (e.g. dictionary word,
    /// 0-9 digit, etc) can be inserted instead. Used for expressing patterns in punctuation and
    /// number Dawgs.
    /// </summary>
    internal const int kPatternUnicharID = 0;

    // dawg.h: Dawg::lang_, type_ and perm_.
    protected internal string lang_;
    protected internal DawgType type_;

    /// <summary>Permuter code that should be used if the word is found in this Dawg.</summary>
    protected internal PermuterType perm_;

    // Variables to construct various edge masks. Formerly:
    // #define NEXT_EDGE_MASK (int64_t) 0xfffffff800000000i64
    // #define FLAGS_MASK     (int64_t) 0x0000000700000000i64
    // #define LETTER_MASK    (int64_t) 0x00000000ffffffffi64
    protected internal ulong next_node_mask_;
    protected internal ulong flags_mask_;
    protected internal ulong letter_mask_;
    protected internal int unicharset_size_;
    protected internal int flag_start_bit_;
    protected internal int next_node_start_bit_;

    // Level of debug statements to print to stdout.
    protected internal int debug_level_;

    // dawg.h: Dawg(DawgType, const std::string &lang, PermuterType, int debug_level).
    protected Dawg(DawgType type, string lang, PermuterType perm, int debug_level)
    {
        lang_ = lang;
        type_ = type;
        perm_ = perm;
        unicharset_size_ = 0;
        debug_level_ = debug_level;
    }

    // dawg.h: Dawg::type.
    internal DawgType type()
    {
        return type_;
    }

    // dawg.h: Dawg::lang.
    internal string lang()
    {
        return lang_;
    }

    // dawg.h: Dawg::permuter.
    internal PermuterType permuter()
    {
        return perm_;
    }

    // dawg.cpp: Dawg::prefix_in_dawg. Returns true if the given word prefix is not
    // contraindicated by the dawg. If requires_complete is true, then the exact complete word
    // must be present.
    internal bool prefix_in_dawg(WERD_CHOICE word, bool requires_complete)
    {
        if (word.empty())
        {
            return !requires_complete;
        }
        long node = 0;
        var end_index = (int)word.length() - 1;
        for (var i = 0; i < end_index; i++)
        {
            var edge = edge_char_of(node, word.unichar_id((uint)i), false);
            if (edge == NO_EDGE)
            {
                return false;
            }
            if ((node = next_node(edge)) == 0)
            {
                // This only happens if all words following this edge terminate --
                // there are no larger words. See Trie::add_word_to_dawg()
                return false;
            }
        }
        // Now check the last character.
        return edge_char_of(node, word.unichar_id((uint)end_index), requires_complete) != NO_EDGE;
    }

    // dawg.cpp: Dawg::word_in_dawg. Returns true if the given word is in the Dawg.
    internal bool word_in_dawg(WERD_CHOICE word)
    {
        return prefix_in_dawg(word, true);
    }

    // dawg.cpp: Dawg::iterate_words (WERD_CHOICE callback). For each word in the Dawg, call
    // the given callback with the word.
    internal void iterate_words(UNICHARSET unicharset, Action<WERD_CHOICE> cb)
    {
        var word = new WERD_CHOICE(unicharset);
        var path = new List<long>();
        iterate_words_rec(word, 0, path, cb);
    }

    // dawg.cpp: Dawg::iterate_words (const char * callback). For each word in the Dawg, call
    // the given callback with the text (UTF-8) version of the word.
    internal void iterate_words(UNICHARSET unicharset, Action<byte[]> cb)
    {
        // dawg.cpp: CallWithUTF8.
        void shim(WERD_CHOICE wc)
        {
            cb(wc.string_and_lengths(null));
        }

        var word = new WERD_CHOICE(unicharset);
        var path = new List<long>();
        iterate_words_rec(word, 0, path, shim);
    }

    // dawg.cpp: Dawg::iterate_words_rec. Recursively iterate over all words in a dawg. path
    // holds the nodes on the way from the root to to_explore and is used to refuse cycles in
    // a malformed dawg.
    private void iterate_words_rec(WERD_CHOICE word_so_far, long to_explore, List<long> path, Action<WERD_CHOICE> cb)
    {
        // A dawg read from a file is only checked for in-bounds edges, not for being acyclic.
        // Do not follow an edge back into a node that is already on the current path, or the
        // recursion never ends.
        if (path.Contains(to_explore))
        {
            TessLog.TPrintf("Dawg has a cycle through node " + to_explore.ToString(CultureInfo.InvariantCulture) + ", not following it\n");
            return;
        }
        path.Add(to_explore);
        var children = new List<NodeChild>();
        unichar_ids_of(to_explore, children, false);
        foreach (var i in children)
        {
            var next_word = new WERD_CHOICE(word_so_far);
            next_word.append_unichar_id(i.unichar_id, 1, 0.0f, 0.0f);
            if (end_of_word(i.edge_ref))
            {
                cb(next_word);
            }
            var next = next_node(i.edge_ref);
            if (next != 0)
            {
                iterate_words_rec(next_word, next, path, cb);
            }
        }
        path.RemoveAt(path.Count - 1);
    }

    // Pure virtual functions that should be implemented by the derived classes.

    /// <summary>Returns the edge that corresponds to the letter out of this node.</summary>
    internal abstract long edge_char_of(long node, int unichar_id, bool word_end);

    /// <summary>
    /// Fills the given list with all the unichar ids (and the corresponding EDGE_REFs) for
    /// which there is an edge out of this node.
    /// </summary>
    internal abstract void unichar_ids_of(long node, List<NodeChild> vec, bool word_end);

    /// <summary>Returns the next node visited by following the edge indicated by the given EDGE_REF.</summary>
    internal abstract long next_node(long edge_ref);

    /// <summary>Returns true if the edge indicated by the given EDGE_REF marks the end of a word.</summary>
    internal abstract bool end_of_word(long edge_ref);

    /// <summary>Returns UNICHAR_ID stored in the edge indicated by the given EDGE_REF.</summary>
    internal abstract int edge_letter(long edge_ref);

    /// <summary>Prints the contents of the node indicated by the given NODE_REF. At most max_num_edges will be printed.</summary>
    internal abstract void print_node(long node, int max_num_edges);

    // dawg.h: Dawg::unichar_id_to_patterns. Fills vec with unichar ids that represent the
    // character classes of the given unichar_id. The base class adds nothing.
    internal virtual void unichar_id_to_patterns(int unichar_id, UNICHARSET unicharset, List<int> vec)
    {
    }

    // dawg.h: Dawg::pattern_loop_edge. Returns the given EDGE_REF if the EDGE_RECORD that it
    // points to has a self loop and the given unichar_id matches the unichar_id stored in the
    // EDGE_RECORD, returns NO_EDGE otherwise. The base class returns false, which converts to
    // EDGE_REF 0 (not NO_EDGE), exactly as upstream.
    internal virtual long pattern_loop_edge(long edge_ref, int unichar_id, bool word_end)
    {
        return 0;
    }

    /// <summary>Returns the next node visited by following this edge.</summary>
    // dawg.h: Dawg::next_node_from_edge_rec.
    protected long next_node_from_edge_rec(ulong edge_rec)
    {
        return (long)((edge_rec & next_node_mask_) >> next_node_start_bit_);
    }

    /// <summary>Returns the marker flag of this edge.</summary>
    // dawg.h: Dawg::marker_flag_from_edge_rec.
    protected bool marker_flag_from_edge_rec(ulong edge_rec)
    {
        return (edge_rec & (MARKER_FLAG << flag_start_bit_)) != 0;
    }

    /// <summary>Returns the direction flag of this edge.</summary>
    // dawg.h: Dawg::direction_from_edge_rec.
    protected int direction_from_edge_rec(ulong edge_rec)
    {
        return (edge_rec & (DIRECTION_FLAG << flag_start_bit_)) != 0 ? BACKWARD_EDGE : FORWARD_EDGE;
    }

    /// <summary>Returns true if this edge marks the end of a word.</summary>
    // dawg.h: Dawg::end_of_word_from_edge_rec.
    protected bool end_of_word_from_edge_rec(ulong edge_rec)
    {
        return (edge_rec & (WERD_END_FLAG << flag_start_bit_)) != 0;
    }

    /// <summary>Returns UNICHAR_ID recorded in this edge.</summary>
    // dawg.h: Dawg::unichar_id_from_edge_rec.
    protected int unichar_id_from_edge_rec(ulong edge_rec)
    {
        return (int)((edge_rec & letter_mask_) >> LETTER_START_BIT);
    }

    /// <summary>Sets the next node link for this edge in the Dawg.</summary>
    // dawg.h: Dawg::set_next_node_in_edge_rec.
    protected void set_next_node_in_edge_rec(ref ulong edge_rec, long value)
    {
        edge_rec &= ~next_node_mask_;
        edge_rec |= ((ulong)(value << next_node_start_bit_) & next_node_mask_);
    }

    /// <summary>Sets this edge record to be the last one in a sequence of edges.</summary>
    // dawg.h: Dawg::set_marker_flag_in_edge_rec.
    protected void set_marker_flag_in_edge_rec(ref ulong edge_rec)
    {
        edge_rec |= (MARKER_FLAG << flag_start_bit_);
    }

    // dawg.h: Dawg::given_greater_than_edge_rec. Sequentially compares the given values of
    // unichar ID, next node and word end marker with the values in the given EDGE_RECORD.
    // Returns: 1 if at any step the given input value exceeds that of edge_rec (and all the
    //            values already checked are the same)
    //          0 if edge_rec_match() returns true
    //         -1 otherwise
    protected int given_greater_than_edge_rec(long next_node, bool word_end, int unichar_id, ulong edge_rec)
    {
        var curr_unichar_id = unichar_id_from_edge_rec(edge_rec);
        var curr_next_node = next_node_from_edge_rec(edge_rec);
        var curr_word_end = end_of_word_from_edge_rec(edge_rec);
        if (edge_rec_match(next_node, word_end, unichar_id, curr_next_node, curr_word_end, curr_unichar_id))
        {
            return 0;
        }
        if (unichar_id > curr_unichar_id)
        {
            return 1;
        }
        if (unichar_id == curr_unichar_id)
        {
            if (next_node > curr_next_node)
            {
                return 1;
            }
            if (next_node == curr_next_node)
            {
                if (word_end && !curr_word_end)
                {
                    return 1;
                }
            }
        }
        return -1;
    }

    // dawg.h: Dawg::edge_rec_match. Returns true if all the values are equal (any value
    // matches next_node if next_node == NO_EDGE, any value matches word_end if word_end is
    // false).
    protected bool edge_rec_match(long next_node, bool word_end, int unichar_id, long other_next_node, bool other_word_end, int other_unichar_id)
    {
        return unichar_id == other_unichar_id &&
               (next_node == NO_EDGE || next_node == other_next_node) &&
               (!word_end || word_end == other_word_end);
    }

    // dawg.cpp: CeilLog2 (the number of bits of n).
    private static int CeilLog2(uint n)
    {
        var bits = 0;
        while (n > 0)
        {
            n >>= 1;
            ++bits;
        }
        return bits;
    }

    // dawg.cpp: Dawg::init. Sets unicharset_size_ and initializes the values of various masks
    // from it.
    protected void init(int unicharset_size)
    {
        if (!(unicharset_size > 0))
        {
            throw new TessErrorException("Dawg.init: unicharset_size must be positive");
        }
        unicharset_size_ = unicharset_size;
        // Set bit masks. We will use the value unicharset_size_ as a null char, so the actual
        // number of unichars is unicharset_size_ + 1.
        flag_start_bit_ = CeilLog2((uint)unicharset_size_);
        next_node_start_bit_ = flag_start_bit_ + NUM_FLAG_BITS;
        letter_mask_ = ~(~0ul << flag_start_bit_);
        next_node_mask_ = ~0ul << (flag_start_bit_ + NUM_FLAG_BITS);
        flags_mask_ = ~(letter_mask_ | next_node_mask_);
    }
}

/// <summary>
/// DawgPosition keeps track of where we are in the primary dawg we're searching as well as
/// where we may be in the "punctuation dawg" which may provide surrounding context
/// (dawg.h: struct DawgPosition).
/// </summary>
internal struct DawgPosition
{
    internal long dawg_ref;
    internal long punc_ref;
    internal sbyte dawg_index;
    internal sbyte punc_index;

    // Have we returned to the punc dawg at the end of the word?
    internal bool back_to_punc;

    // dawg.h: DawgPosition() = default, with the member initializers NO_EDGE, NO_EDGE, -1, -1
    // and false. default(DawgPosition) does not run this constructor.
    public DawgPosition()
    {
        dawg_ref = Dawg.NO_EDGE;
        punc_ref = Dawg.NO_EDGE;
        dawg_index = -1;
        punc_index = -1;
        back_to_punc = false;
    }

    // dawg.h: DawgPosition(int dawg_idx, EDGE_REF dawgref, int punc_idx, EDGE_REF puncref, bool backtopunc).
    internal DawgPosition(int dawg_idx, long dawgref, int punc_idx, long puncref, bool backtopunc)
    {
        dawg_ref = dawgref;
        punc_ref = puncref;
        dawg_index = (sbyte)dawg_idx;
        punc_index = (sbyte)punc_idx;
        back_to_punc = backtopunc;
    }

    // dawg.h: DawgPosition::operator==.
    public static bool operator ==(DawgPosition left, DawgPosition right)
    {
        return left.dawg_index == right.dawg_index && left.dawg_ref == right.dawg_ref &&
               left.punc_index == right.punc_index && left.punc_ref == right.punc_ref &&
               left.back_to_punc == right.back_to_punc;
    }

    public static bool operator !=(DawgPosition left, DawgPosition right)
    {
        return !(left == right);
    }

    public override bool Equals(object? obj)
    {
        return obj is DawgPosition other && this == other;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(dawg_index, dawg_ref, punc_index, punc_ref, back_to_punc);
    }
}

/// <summary>The positions kept for one word in the dawgs (dawg.h: class DawgPositionVector).</summary>
internal sealed class DawgPositionVector : List<DawgPosition>
{
    /// <summary>
    /// Hard upper bound on the number of positions kept for one word. Real dictionaries only
    /// ever need a handful, but a crafted set of dawgs (every node accepting every unichar,
    /// with pattern and end-of-word edges everywhere) makes the number of distinct positions
    /// grow with the square of the word length, and add_unique() is linear in it.
    /// </summary>
    internal const int kMaxPositions = 256;

    // dawg.h: DawgPositionVector::add_unique. Adds an entry for the given dawg_index with the
    // given node to the vec. Returns false if the same entry already exists in the vector or
    // if kMaxPositions has been reached, true otherwise.
    internal bool add_unique(DawgPosition new_pos, bool debug, string debug_msg)
    {
        if (Count >= kMaxPositions)
        {
            if (debug)
            {
                TessLog.TPrintf(debug_msg + "dropped, too many dawg positions\n");
            }
            return false;
        }
        foreach (var position in this)
        {
            if (position == new_pos)
            {
                return false;
            }
        }
        Add(new_pos);
        if (debug)
        {
            var text = new StringBuilder();
            text.Append(debug_msg).Append('[').Append(new_pos.dawg_index.ToString(CultureInfo.InvariantCulture)).Append(", ")
                .Append(new_pos.dawg_ref.ToString(CultureInfo.InvariantCulture)).Append("] [punc: ")
                .Append(new_pos.punc_ref.ToString(CultureInfo.InvariantCulture))
                .Append(new_pos.back_to_punc ? " returned" : string.Empty).Append("]\n");
            TessLog.TPrintf(text.ToString());
        }
        return true;
    }
}
