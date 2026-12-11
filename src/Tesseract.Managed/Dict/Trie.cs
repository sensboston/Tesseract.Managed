// Port of Tesseract 5.5.5 src/dict/trie.h and src/dict/trie.cpp, as far as the LSTM recognition
// path uses it: Dict::Load builds the user words, user patterns and (empty) document tries with
// read_and_add_word_list, initialize_patterns and read_pattern_list, and Dict::add_document_word
// calls add_word_to_dawg and clear.
//
// Not ported (the trie is reduced and written to a dawg only by the training tools
// wordlist2dawg and combine_lang_model, never while recognizing):
//   - trie_to_dawg, eliminate_redundant_edges, reduce_lettered_edges, sort_edges,
//     reduce_node_input and can_be_eliminated,
//   - print_all (called only from trie_to_dawg),
//   - get_reverse_policy_name and RTLReversePolicyNames (used only to print the policy of the
//     wordlist2dawg command line).
// Differences forced by managed code: an EDGE_RECORD pointer into a std::vector becomes the
// vector and an index, a C string read with fgets becomes a byte array read with the same
// buffer rule (see FGets), and the node records are garbage collected.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Dict;

/// <summary>The forward and backward edges of a trie node (trie.h: struct TRIE_NODE_RECORD).</summary>
internal sealed class TRIE_NODE_RECORD
{
    internal readonly List<ulong> forward_edges = new List<ulong>();
    internal readonly List<ulong> backward_edges = new List<ulong>();
}

/// <summary>
/// Concrete class for Trie data structure that allows to store a list of words (extends Dawg
/// base class) as well as dynamically add new words. This class stores a vector of
/// TRIE_NODE_RECORDs, each of which has a vector of forward and backward edges
/// (trie.h: class Trie).
/// </summary>
internal class Trie : Dawg
{
    /// <summary>trie.h: Trie::RTLReversePolicy.</summary>
    internal enum RTLReversePolicy
    {
        RRP_DO_NO_REVERSE,
        RRP_REVERSE_IF_HAS_RTL,
        RRP_FORCE_REVERSE
    }

    // dict.h: CHARS_PER_LINE, the size of the fgets buffer of read_word_list and
    // read_pattern_list.
    private const int CHARS_PER_LINE = 500;

    /// <summary>Minimum number of concrete characters at the beginning of user patterns.</summary>
    internal const int kSaneNumConcreteChars = 0;

    // Various unicode whitespace characters are used to denote unichar patterns (character
    // classifier would never produce these whitespace characters as a valid classification).
    internal const string kAlphaPatternUnicode = "\u2000";
    internal const string kDigitPatternUnicode = "\u2001";
    internal const string kAlphanumPatternUnicode = "\u2002";
    internal const string kPuncPatternUnicode = "\u2003";
    internal const string kLowerPatternUnicode = "\u2004";
    internal const string kUpperPatternUnicode = "\u2005";

    // Member variables.

    // vector of nodes in the Trie
    protected internal readonly List<TRIE_NODE_RECORD> nodes_ = new List<TRIE_NODE_RECORD>();

    // Freelist of edges in the root backwards node that were previously zeroed.
    protected internal readonly List<long> root_back_freelist_ = new List<long>();

    // Index of each live edge in the root backwards node, keyed by its next node and unichar
    // id (see root_back_key), so that removing one when a word is extended does not require a
    // linear search of that huge node.
    protected internal readonly Dictionary<long, long> root_back_index_ = new Dictionary<long, long>();

    // sum of all edges (forward and backward)
    protected internal ulong num_edges_;

    // mask for EDGE_REF to extract direction
    protected internal ulong deref_direction_mask_;

    // mask for EDGE_REF to extract node index
    protected internal ulong deref_node_index_mask_;

    // Variables for translating character class codes denoted in user patterns file to the
    // unichar ids used to represent them in a Trie.
    protected internal int alpha_pattern_;
    protected internal int digit_pattern_;
    protected internal int alphanum_pattern_;
    protected internal int punc_pattern_;
    protected internal int lower_pattern_;
    protected internal int upper_pattern_;
    protected internal bool initialized_patterns_;

    // trie.h: Trie::Trie.
    internal Trie(DawgType type, string lang, PermuterType perm, int unicharset_size, int debug_level)
        : base(type, lang, perm, debug_level)
    {
        init(unicharset_size);
        deref_node_index_mask_ = ~letter_mask_;
        new_dawg_node(); // need to allocate node 0
    }

    // trie.cpp: root_back_key. Returns the key of a backward edge of the root node in
    // root_back_index_. A node has at most one forward edge per unichar id, so the pair is
    // unique.
    private static long root_back_key(long next_node, int unichar_id)
    {
        return (next_node << 32) | (long)unichar_id;
    }

    // Reference to the edge record at the index in the list (the managed form of an
    // EDGE_RECORD pointer). The reference is valid until the list is modified.
    private static ref ulong edge_at(List<ulong> edges, long index)
    {
        return ref CollectionsMarshal.AsSpan(edges)[(int)index];
    }

    // REFFORMAT ("%" PRId64).
    private static string REF(long value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // trie.cpp: Trie::clear. Reset the Trie to empty.
    internal void clear()
    {
        nodes_.Clear();
        root_back_freelist_.Clear();
        root_back_index_.Clear();
        num_edges_ = 0;
        new_dawg_node(); // Need to allocate node 0.
    }

    // trie.h: Trie::edge_char_of. Returns the edge that corresponds to the letter out of this node.
    internal override long edge_char_of(long node_ref, int unichar_id, bool word_end)
    {
        if (!edge_char_of(node_ref, NO_EDGE, FORWARD_EDGE, word_end, unichar_id, out _, out var edge_index))
        {
            return NO_EDGE;
        }
        return make_edge_ref(node_ref, edge_index);
    }

    // trie.h: Trie::unichar_ids_of. Fills the given list with all the unichar ids (and the
    // corresponding EDGE_REFs) for which there is an edge out of this node.
    internal override void unichar_ids_of(long node, List<NodeChild> vec, bool word_end)
    {
        var forward_edges = nodes_[(int)node].forward_edges;
        for (var i = 0; i < forward_edges.Count; ++i)
        {
            var edge = forward_edges[i];
            if (!word_end || end_of_word_from_edge_rec(edge))
            {
                vec.Add(new NodeChild(unichar_id_from_edge_rec(edge), make_edge_ref(node, i)));
            }
        }
    }

    // trie.h: Trie::next_node. Returns the next node visited by following the edge indicated
    // by the given EDGE_REF.
    internal override long next_node(long edge_ref)
    {
        if (edge_ref == NO_EDGE || num_edges_ == 0)
        {
            return NO_EDGE;
        }
        return next_node_from_edge_rec(deref_edge_ref(edge_ref));
    }

    // trie.h: Trie::end_of_word. Returns true if the edge indicated by the given EDGE_REF
    // marks the end of a word.
    internal override bool end_of_word(long edge_ref)
    {
        if (edge_ref == NO_EDGE || num_edges_ == 0)
        {
            return false;
        }
        return end_of_word_from_edge_rec(deref_edge_ref(edge_ref));
    }

    // trie.h: Trie::edge_letter. Returns UNICHAR_ID stored in the edge indicated by the given EDGE_REF.
    internal override int edge_letter(long edge_ref)
    {
        if (edge_ref == NO_EDGE || num_edges_ == 0)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        return unichar_id_from_edge_rec(deref_edge_ref(edge_ref));
    }

    // trie.h: Trie::KillEdge. Sets the UNICHAR_ID in the given edge_rec to unicharset_size_,
    // marking the edge dead.
    internal void KillEdge(ref ulong edge_rec)
    {
        edge_rec &= ~letter_mask_;
        edge_rec |= (ulong)unicharset_size_ << LETTER_START_BIT;
    }

    // trie.h: Trie::DeadEdge.
    internal bool DeadEdge(ulong edge_rec)
    {
        return unichar_id_from_edge_rec(edge_rec) == unicharset_size_;
    }

    // trie.cpp: Trie::print_node. Prints the contents of the node indicated by the given
    // NODE_REF. At most max_num_edges will be printed.
    internal override void print_node(long node, int max_num_edges)
    {
        if (node == NO_EDGE)
        {
            return; // nothing to print
        }
        var node_ptr = nodes_[(int)node];
        var num_fwd = node_ptr.forward_edges.Count;
        var num_bkw = node_ptr.backward_edges.Count;
        List<ulong> vec;
        var text = new StringBuilder();
        for (var dir = 0; dir < 2; ++dir)
        {
            if (dir == 0)
            {
                vec = node_ptr.forward_edges;
                text.Append(REF(node)).Append(" (").Append(num_fwd.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(num_bkw.ToString(CultureInfo.InvariantCulture)).Append("): ");
            }
            else
            {
                vec = node_ptr.backward_edges;
                text.Append('\t');
            }
            int i;
            for (i = 0; (dir == 0 ? i < num_fwd : i < num_bkw) && i < max_num_edges; ++i)
            {
                if (DeadEdge(vec[i]))
                {
                    continue;
                }
                text.Append(edge_rec_string(vec[i]));
                text.Append(' ');
            }
            if (dir == 0 ? i < num_fwd : i < num_bkw)
            {
                text.Append("...");
            }
            text.Append('\n');
        }
        TessLog.TPrintf(text.ToString());
    }

    // trie.cpp: Trie::read_and_add_word_list. Reads a list of words from the given file and
    // adds into the Trie. Calls WERD_CHOICE::reverse_unichar_ids_if_rtl() according to the
    // reverse policy and information in the unicharset. Returns false on error.
    internal bool read_and_add_word_list(string filename, UNICHARSET unicharset, RTLReversePolicy reverse_policy)
    {
        var word_list = new List<byte[]>();
        if (!read_word_list(filename, word_list))
        {
            return false;
        }
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(word_list), (s1, s2) => s1.Length > s2.Length);
        return add_word_list(word_list, unicharset, reverse_policy);
    }

    // trie.cpp: Trie::read_word_list. Reads a list of words from the given file. Returns
    // false on error.
    internal bool read_word_list(string filename, List<byte[]> words)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(filename);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        var word_count = 0;
        var position = 0;
        byte[] line_str;
        while (FGets(data, ref position, CHARS_PER_LINE, out line_str))
        {
            var word_str = chomp_string(line_str); // remove newline
            ++word_count;
            if (debug_level_ != 0 && word_count % 10000 == 0)
            {
                TessLog.TPrintf("Read " + word_count.ToString(CultureInfo.InvariantCulture) + " words so far\n");
            }
            words.Add(word_str);
        }
        if (debug_level_ != 0)
        {
            TessLog.TPrintf("Read " + word_count.ToString(CultureInfo.InvariantCulture) + " words total.\n");
        }
        return true;
    }

    // trie.cpp: Trie::add_word_list. Adds a list of words previously read using
    // read_word_list to the trie using the given unicharset and reverse_policy to convert to
    // unichar-ids. Returns false on error.
    internal bool add_word_list(List<byte[]> words, UNICHARSET unicharset, RTLReversePolicy reverse_policy)
    {
        foreach (var i in words)
        {
            var word = new WERD_CHOICE(i, unicharset);
            if (word.empty() || word.contains_unichar_id(UNICHAR.INVALID_UNICHAR_ID))
            {
                continue;
            }
            if ((reverse_policy == RTLReversePolicy.RRP_REVERSE_IF_HAS_RTL && word.has_rtl_unichar_id()) ||
                reverse_policy == RTLReversePolicy.RRP_FORCE_REVERSE)
            {
                word.reverse_and_mirror_unichar_ids();
            }
            if (!word_in_dawg(word))
            {
                add_word_to_dawg(word);
                if (!word_in_dawg(word))
                {
                    TessLog.TPrintf("Error: word '" + Encoding.UTF8.GetString(i) + "' not in DAWG after adding it\n");
                    return false;
                }
            }
        }
        return true;
    }

    // trie.cpp: Trie::initialize_patterns. Initializes the values of *_pattern_ unichar ids.
    // This function should be called before calling read_pattern_list().
    internal void initialize_patterns(UNICHARSET unicharset)
    {
        unicharset.unichar_insert(kAlphaPatternUnicode);
        alpha_pattern_ = unicharset.unichar_to_id(kAlphaPatternUnicode);
        unicharset.unichar_insert(kDigitPatternUnicode);
        digit_pattern_ = unicharset.unichar_to_id(kDigitPatternUnicode);
        unicharset.unichar_insert(kAlphanumPatternUnicode);
        alphanum_pattern_ = unicharset.unichar_to_id(kAlphanumPatternUnicode);
        unicharset.unichar_insert(kPuncPatternUnicode);
        punc_pattern_ = unicharset.unichar_to_id(kPuncPatternUnicode);
        unicharset.unichar_insert(kLowerPatternUnicode);
        lower_pattern_ = unicharset.unichar_to_id(kLowerPatternUnicode);
        unicharset.unichar_insert(kUpperPatternUnicode);
        upper_pattern_ = unicharset.unichar_to_id(kUpperPatternUnicode);
        initialized_patterns_ = true;
        unicharset_size_ = unicharset.size();
    }

    // trie.cpp: Trie::unichar_id_to_patterns. Fills in the given unichar id vector with the
    // unichar ids that represent the patterns of the character classes of the given unichar_id.
    internal override void unichar_id_to_patterns(int unichar_id, UNICHARSET unicharset, List<int> vec)
    {
        var is_alpha = unicharset.get_isalpha(unichar_id);
        if (is_alpha)
        {
            vec.Add(alpha_pattern_);
            vec.Add(alphanum_pattern_);
            if (unicharset.get_islower(unichar_id))
            {
                vec.Add(lower_pattern_);
            }
            else if (unicharset.get_isupper(unichar_id))
            {
                vec.Add(upper_pattern_);
            }
        }
        if (unicharset.get_isdigit(unichar_id))
        {
            vec.Add(digit_pattern_);
            if (!is_alpha)
            {
                vec.Add(alphanum_pattern_);
            }
        }
        if (unicharset.get_ispunctuation(unichar_id))
        {
            vec.Add(punc_pattern_);
        }
    }

    // trie.cpp: Trie::character_class_to_pattern. Returns the pattern unichar id for the
    // given character class code.
    protected int character_class_to_pattern(byte ch)
    {
        if (ch == (byte)'c')
        {
            return alpha_pattern_;
        }
        else if (ch == (byte)'d')
        {
            return digit_pattern_;
        }
        else if (ch == (byte)'n')
        {
            return alphanum_pattern_;
        }
        else if (ch == (byte)'p')
        {
            return punc_pattern_;
        }
        else if (ch == (byte)'a')
        {
            return lower_pattern_;
        }
        else if (ch == (byte)'A')
        {
            return upper_pattern_;
        }
        else
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
    }

    // trie.cpp: Trie::read_pattern_list. Inserts the list of patterns from the given file
    // into the Trie. The pattern list file should contain one pattern per line in UTF-8
    // format. Each pattern can contain any non-whitespace characters, however only the
    // patterns that contain characters from the unicharset of the corresponding language will
    // be useful. The only meta character is '\'. To be used in a pattern as an ordinary string
    // it should be escaped with '\' (e.g. string "C:\Documents" should be written in the
    // patterns file as "C:\\Documents"). This function supports a very limited regular
    // expression syntax. One can express a character, a certain character class and a number
    // of times the entity should be repeated in the pattern.
    //
    // To denote a character class use one of:
    // \c - unichar for which UNICHARSET::get_isalpha() is true (character)
    // \d - unichar for which UNICHARSET::get_isdigit() is true
    // \n - unichar for which UNICHARSET::get_isdigit() or UNICHARSET::isalpha() are true
    // \p - unichar for which UNICHARSET::get_ispunct() is true
    // \a - unichar for which UNICHARSET::get_islower() is true
    // \A - unichar for which UNICHARSET::get_isupper() is true
    //
    // \* could be specified after each character or pattern to indicate that the
    // character/pattern can be repeated any number of times before the next character/pattern
    // occurs.
    //
    // Examples:
    // 1-8\d\d-GOOG-411 will be expanded to strings: 1-800-GOOG-411, 1-801-GOOG-411, ...
    // 1-899-GOOG-411.
    // http://www.\n\*.com will be expanded to strings like: http://www.a.com
    // http://www.a123.com ... http://www.ABCDefgHIJKLMNop.com
    internal bool read_pattern_list(string filename, UNICHARSET unicharset)
    {
        if (!initialized_patterns_)
        {
            TessLog.TPrintf("please call initialize_patterns() before read_pattern_list()\n");
            return false;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(filename);
        }
        catch (IOException)
        {
            TessLog.TPrintf("Error opening pattern file " + filename + "\n");
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            TessLog.TPrintf("Error opening pattern file " + filename + "\n");
            return false;
        }
        catch (ArgumentException)
        {
            TessLog.TPrintf("Error opening pattern file " + filename + "\n");
            return false;
        }
        catch (NotSupportedException)
        {
            TessLog.TPrintf("Error opening pattern file " + filename + "\n");
            return false;
        }

        var pattern_count = 0;
        var position = 0;
        byte[] raw_line;
        while (FGets(data, ref position, CHARS_PER_LINE, out raw_line))
        {
            var str = chomp_string(raw_line); // remove newline
            // Parse the pattern and construct a unichar id vector. Record the number of
            // repetitions of each unichar in the parallel vector.
            var word = new WERD_CHOICE(unicharset);
            var repetitions_vec = new List<bool>();
            var str_ptr = 0;
            var step = unicharset.step(str.AsSpan(str_ptr));
            var failed = false;
            while (step > 0)
            {
                var curr_unichar_id = UNICHAR.INVALID_UNICHAR_ID;
                if (step == 1 && CharAt(str, str_ptr) == (byte)'\\')
                {
                    ++str_ptr;
                    if (CharAt(str, str_ptr) == (byte)'\\')
                    {
                        // regular '\' unichar that was escaped
                        curr_unichar_id = unicharset.unichar_to_id(str.AsSpan(str_ptr), step);
                    }
                    else
                    {
                        // TODO (upstream, disabled): enforce kSaneNumConcreteChars if it is
                        // ever not 0.
                        // Parse character class from expression.
                        curr_unichar_id = character_class_to_pattern(CharAt(str, str_ptr));
                    }
                }
                else
                {
                    curr_unichar_id = unicharset.unichar_to_id(str.AsSpan(str_ptr), step);
                }
                if (curr_unichar_id == UNICHAR.INVALID_UNICHAR_ID)
                {
                    failed = true;
                    break; // failed to parse this pattern
                }
                word.append_unichar_id(curr_unichar_id, 1, 0.0f, 0.0f);
                repetitions_vec.Add(false);
                str_ptr += step;
                step = unicharset.step(str.AsSpan(str_ptr));
                // Check if there is a repetition pattern specified after this unichar.
                if (step == 1 && CharAt(str, str_ptr) == (byte)'\\' && CharAt(str, str_ptr + 1) == (byte)'*')
                {
                    repetitions_vec[repetitions_vec.Count - 1] = true;
                    str_ptr += 2;
                    step = unicharset.step(str.AsSpan(str_ptr));
                }
            }
            if (failed)
            {
                TessLog.TPrintf("Invalid user pattern " + Encoding.UTF8.GetString(str) + "\n");
                continue;
            }
            // Insert the pattern into the trie.
            if (debug_level_ > 2)
            {
                TessLog.TPrintf("Inserting expanded user pattern " + word.debug_string() + "\n");
            }
            if (!word_in_dawg(word))
            {
                add_word_to_dawg(word, repetitions_vec);
                if (!word_in_dawg(word))
                {
                    TessLog.TPrintf("Error: failed to insert pattern '" + Encoding.UTF8.GetString(str) + "'\n");
                }
            }
            ++pattern_count;
        }
        if (debug_level_ != 0)
        {
            TessLog.TPrintf("Read " + pattern_count.ToString(CultureInfo.InvariantCulture) + " valid patterns from " + filename + "\n");
        }
        return true;
    }

    // trie.h: Trie::pattern_loop_edge. Returns the given EDGE_REF if the EDGE_RECORD that it
    // points to has a self loop and the given unichar_id matches the unichar_id stored in the
    // EDGE_RECORD, returns NO_EDGE otherwise.
    internal override long pattern_loop_edge(long edge_ref, int unichar_id, bool word_end)
    {
        if (edge_ref == NO_EDGE)
        {
            return NO_EDGE;
        }
        var edge_rec = deref_edge_ref(edge_ref);
        return marker_flag_from_edge_rec(edge_rec) &&
               unichar_id == unichar_id_from_edge_rec(edge_rec) &&
               word_end == end_of_word_from_edge_rec(edge_rec)
            ? edge_ref
            : NO_EDGE;
    }

    // trie.cpp: Trie::add_word_to_dawg. Adds a word to the Trie (creates the necessary nodes
    // and edges).
    //
    // If repetitions vector is not null, each entry in the vector indicates whether the
    // unichar id with the corresponding index in the word is allowed to repeat an unlimited
    // number of times. For each entry that is true, MARKER flag of the corresponding edge
    // created for this unichar id is set to true).
    //
    // Return true if add succeeded, false otherwise (e.g. when a word contained an invalid
    // unichar id or the trie was getting too large and was cleared).
    internal bool add_word_to_dawg(WERD_CHOICE word, List<bool>? repetitions)
    {
        if (word.length() <= 0)
        {
            return false; // can't add empty words
        }
        if (repetitions != null)
        {
            if (repetitions.Count != word.length())
            {
                throw new TessErrorException("Trie.add_word_to_dawg: repetitions->size() == word.length()");
            }
        }
        // Make sure the word does not contain invalid unchar ids.
        for (uint i = 0; i < word.length(); ++i)
        {
            if (word.unichar_id(i) < 0 || word.unichar_id(i) >= unicharset_size_)
            {
                return false;
            }
        }

        List<ulong>? edge_vec;
        long last_node = 0;
        long the_next_node;
        var marker_flag = false;
        long edge_index;
        var still_finding_chars = true;
        var word_end = false;
        var add_failed = false;
        bool found;

        if (debug_level_ > 1)
        {
            word.print("\nAdding word: ");
        }

        int unichar_id;
        uint k;
        for (k = 0; k < word.length() - 1; ++k)
        {
            unichar_id = word.unichar_id(k);
            marker_flag = repetitions != null ? repetitions[(int)k] : false;
            if (debug_level_ > 1)
            {
                TessLog.TPrintf("Adding letter " + unichar_id.ToString(CultureInfo.InvariantCulture) + "\n");
            }
            if (still_finding_chars)
            {
                found = edge_char_of(last_node, NO_EDGE, FORWARD_EDGE, word_end, unichar_id, out edge_vec, out edge_index);
                if (found && debug_level_ > 1)
                {
                    TessLog.TPrintf("exploring edge " + REF(edge_index) + " in node " + REF(last_node) + "\n");
                }
                if (!found)
                {
                    still_finding_chars = false;
                }
                else if (next_node_from_edge_rec(edge_vec![(int)edge_index]) == 0)
                {
                    // We hit the end of an existing word, but the new word is longer. In this
                    // case we have to disconnect the existing word from the backwards root
                    // node, mark the current position as end-of-word and add new nodes for
                    // the increased length.
                    word_end = true;
                    still_finding_chars = false;
                    remove_edge(last_node, 0, word_end, unichar_id);
                }
                else
                {
                    // We have to add a new branch here for the new word.
                    if (marker_flag)
                    {
                        set_marker_flag_in_edge_rec(ref edge_at(edge_vec!, edge_index));
                    }
                    last_node = next_node_from_edge_rec(edge_vec![(int)edge_index]);
                }
            }
            if (!still_finding_chars)
            {
                the_next_node = new_dawg_node();
                if (debug_level_ > 1)
                {
                    TessLog.TPrintf("adding node " + REF(the_next_node) + "\n");
                }
                if (the_next_node == 0)
                {
                    add_failed = true;
                    break;
                }
                if (!add_new_edge(last_node, the_next_node, marker_flag, word_end, unichar_id))
                {
                    add_failed = true;
                    break;
                }
                word_end = false;
                last_node = the_next_node;
            }
        }
        the_next_node = 0;
        unichar_id = word.unichar_id(k);
        marker_flag = repetitions != null ? repetitions[(int)k] : false;
        if (debug_level_ > 1)
        {
            TessLog.TPrintf("Adding letter " + unichar_id.ToString(CultureInfo.InvariantCulture) + "\n");
        }
        if (still_finding_chars &&
            edge_char_of(last_node, NO_EDGE, FORWARD_EDGE, false, unichar_id, out edge_vec, out edge_index))
        {
            // An extension of this word already exists in the trie, so we only have to add the
            // ending flags in both directions.
            add_word_ending(edge_vec, edge_index, next_node_from_edge_rec(edge_vec[(int)edge_index]), marker_flag, unichar_id);
        }
        else
        {
            // Add a link to node 0. All leaves connect to node 0 so the back links can be used
            // in reduction to a dawg. This root backward node has one edge entry for every
            // word, (except prefixes of longer words) so it is huge.
            if (!add_failed && !add_new_edge(last_node, the_next_node, marker_flag, true, unichar_id))
            {
                add_failed = true;
            }
        }
        if (add_failed)
        {
            TessLog.TPrintf("Re-initializing document dictionary...\n");
            clear();
            return false;
        }
        else
        {
            return true;
        }
    }

    // trie.h: Trie::add_word_to_dawg(const WERD_CHOICE &word).
    internal bool add_word_to_dawg(WERD_CHOICE word)
    {
        return add_word_to_dawg(word, null);
    }

    // The structure of an EDGE_REF for Trie edges is as follows:
    // [LETTER_START_BIT, flag_start_bit_): edge index in *_edges in a TRIE_NODE_RECORD
    // [flag_start_bit, 30th bit]: node index in nodes (TRIE_NODES vector)
    //
    // With this arrangement there are enough bits to represent edge indices (each node can
    // have at most unicharset_size_ forward edges and the position of flag_start_bit is set to
    // be log2(unicharset_size_)). It is also possible to accommodate a maximum number of nodes
    // that is at least as large as that of the SquishedDawg representation (in SquishedDawg
    // each EDGE_RECORD has 32-(flag_start_bit+NUM_FLAG_BITS) bits to represent the next node
    // index).

    // trie.h: Trie::deref_edge_ref. Returns the EDGE_RECORD after decoding the location of the
    // edge from the information in the given EDGE_REF. This function assumes that EDGE_REF
    // holds valid node/edge indices.
    protected ulong deref_edge_ref(long edge_ref)
    {
        var edge_index = (int)(((ulong)edge_ref & letter_mask_) >> LETTER_START_BIT);
        var node_index = (int)(((ulong)edge_ref & deref_node_index_mask_) >> flag_start_bit_);
        var node_rec = nodes_[node_index];
        return node_rec.forward_edges[edge_index];
    }

    // trie.h: Trie::make_edge_ref. Constructs EDGE_REF from the given node_index and edge_index.
    protected long make_edge_ref(long node_index, long edge_index)
    {
        return (node_index << flag_start_bit_) | (edge_index << LETTER_START_BIT);
    }

    // trie.h: Trie::link_edge. Sets up this edge record to the requested values.
    protected void link_edge(ref ulong edge, long nxt, bool repeats, int direction, bool word_end, int unichar_id)
    {
        ulong flags = 0;
        if (repeats)
        {
            flags |= MARKER_FLAG;
        }
        if (word_end)
        {
            flags |= WERD_END_FLAG;
        }
        if (direction == BACKWARD_EDGE)
        {
            flags |= DIRECTION_FLAG;
        }
        edge = ((ulong)(nxt << next_node_start_bit_)) | (flags << flag_start_bit_) |
               ((ulong)unichar_id << LETTER_START_BIT);
    }

    // trie.h: Trie::print_edge_rec. Text of the given EDGE_RECORD.
    private string edge_rec_string(ulong edge_rec)
    {
        return "|" + REF(next_node_from_edge_rec(edge_rec)) + "|" +
               (marker_flag_from_edge_rec(edge_rec) ? "R," : string.Empty) +
               (direction_from_edge_rec(edge_rec) == FORWARD_EDGE ? "F" : "B") +
               (end_of_word_from_edge_rec(edge_rec) ? ",E" : string.Empty) + "|" +
               unichar_id_from_edge_rec(edge_rec).ToString(CultureInfo.InvariantCulture) + "|";
    }

    // trie.h: Trie::print_edge_rec. Prints the given EDGE_RECORD.
    protected void print_edge_rec(ulong edge_rec)
    {
        TessLog.TPrintf(edge_rec_string(edge_rec));
    }

    // trie.cpp: Trie::edge_char_of. Finds the edge with the given direction, word_end and
    // unichar_id in the node indicated by node_ref. Fills in the edge vector and the index of
    // the edge with the values corresponding to the edge found (the managed form of the
    // EDGE_RECORD pointer). Returns true if an edge was found.
    protected bool edge_char_of(long node_ref, long next_node, int direction, bool word_end, int unichar_id,
        [NotNullWhen(true)] out List<ulong>? edge_vec, out long edge_index)
    {
        edge_vec = null;
        edge_index = 0;
        if (debug_level_ == 3)
        {
            TessLog.TPrintf("edge_char_of() given node_ref " + REF(node_ref) + " next_node " + REF(next_node) +
                            " direction " + direction.ToString(CultureInfo.InvariantCulture) + " word_end " +
                            (word_end ? "1" : "0") + " unichar_id " + unichar_id.ToString(CultureInfo.InvariantCulture) +
                            ", exploring node:\n");
            if (node_ref != NO_EDGE)
            {
                print_node(node_ref, nodes_[(int)node_ref].forward_edges.Count);
            }
        }
        if (node_ref == NO_EDGE)
        {
            return false;
        }
        var vec = direction == FORWARD_EDGE ? nodes_[(int)node_ref].forward_edges : nodes_[(int)node_ref].backward_edges;
        var vec_size = vec.Count;
        if (node_ref == 0 && direction == FORWARD_EDGE)
        {
            // binary search
            long start = 0;
            long end = vec_size - 1;
            long k;
            int compare;
            while (start <= end)
            {
                k = (start + end) >> 1; // (start + end) / 2
                compare = given_greater_than_edge_rec(next_node, word_end, unichar_id, vec[(int)k]);
                if (compare == 0)
                {
                    // given == vec[k]
                    edge_vec = vec;
                    edge_index = k;
                    return true;
                }
                else if (compare == 1)
                {
                    // given > vec[k]
                    start = k + 1;
                }
                else
                {
                    // given < vec[k]
                    end = k - 1;
                }
            }
        }
        else
        {
            // linear search
            for (var i = 0; i < vec_size; ++i)
            {
                var edge_rec = vec[i];
                if (edge_rec_match(next_node, word_end, unichar_id, next_node_from_edge_rec(edge_rec),
                                   end_of_word_from_edge_rec(edge_rec), unichar_id_from_edge_rec(edge_rec)))
                {
                    edge_vec = vec;
                    edge_index = i;
                    return true;
                }
            }
        }
        return false; // not found
    }

    // trie.cpp: Trie::add_edge_linkage. Adds an single edge linkage between node1 and node2 in
    // the direction indicated by direction argument.
    protected bool add_edge_linkage(long node1, long node2, bool marker_flag, int direction, bool word_end, int unichar_id)
    {
        var vec = direction == FORWARD_EDGE ? nodes_[(int)node1].forward_edges : nodes_[(int)node1].backward_edges;
        int search_index;
        if (node1 == 0 && direction == FORWARD_EDGE)
        {
            search_index = 0; // find the index to make the add sorted
            while (search_index < vec.Count &&
                   given_greater_than_edge_rec(node2, word_end, unichar_id, vec[search_index]) == 1)
            {
                search_index++;
            }
        }
        else
        {
            search_index = vec.Count; // add is unsorted, so index does not matter
        }
        ulong edge_rec = 0;
        link_edge(ref edge_rec, node2, marker_flag, direction, word_end, unichar_id);
        if (node1 == 0 && direction == BACKWARD_EDGE)
        {
            long edge_index;
            if (root_back_freelist_.Count != 0)
            {
                edge_index = root_back_freelist_[root_back_freelist_.Count - 1];
                root_back_freelist_.RemoveAt(root_back_freelist_.Count - 1);
                vec[(int)edge_index] = edge_rec;
            }
            else
            {
                edge_index = vec.Count;
                vec.Add(edge_rec);
            }
            root_back_index_[root_back_key(node2, unichar_id)] = edge_index;
        }
        else if (search_index < vec.Count)
        {
            vec.Insert(search_index, edge_rec);
        }
        else
        {
            vec.Add(edge_rec);
        }
        if (debug_level_ > 1)
        {
            TessLog.TPrintf("new edge in nodes_[" + REF(node1) + "]: " + edge_rec_string(edge_rec) + "\n");
        }
        num_edges_++;
        return true;
    }

    // trie.h: Trie::add_new_edge. Adds forward edge linkage from node1 to node2 and the
    // corresponding backward edge linkage in the other direction.
    protected bool add_new_edge(long node1, long node2, bool repeats, bool word_end, int unichar_id)
    {
        return add_edge_linkage(node1, node2, repeats, FORWARD_EDGE, word_end, unichar_id) &&
               add_edge_linkage(node2, node1, repeats, BACKWARD_EDGE, word_end, unichar_id);
    }

    // trie.cpp: Trie::add_word_ending. Sets the word ending flags in an already existing edge
    // pair (edge is the forward edge at edge_index of edge_vec).
    protected void add_word_ending(List<ulong> edge_vec, long edge_index, long the_next_node, bool marker_flag, int unichar_id)
    {
        if (!edge_char_of(the_next_node, NO_EDGE, BACKWARD_EDGE, false, unichar_id, out var back_edge_vec, out var back_edge_index))
        {
            throw new TessErrorException("Trie.add_word_ending: backward edge not found");
        }
        if (marker_flag)
        {
            edge_at(back_edge_vec, back_edge_index) |= MARKER_FLAG << flag_start_bit_;
            edge_at(edge_vec, edge_index) |= MARKER_FLAG << flag_start_bit_;
        }
        // Mark both directions as end of word.
        edge_at(back_edge_vec, back_edge_index) |= WERD_END_FLAG << flag_start_bit_;
        edge_at(edge_vec, edge_index) |= WERD_END_FLAG << flag_start_bit_;
    }

    // trie.cpp: Trie::new_dawg_node. Allocates space for a new node in the Trie.
    protected long new_dawg_node()
    {
        nodes_.Add(new TRIE_NODE_RECORD());
        return nodes_.Count - 1;
    }

    // trie.cpp: Trie::remove_edge_linkage. Removes a single edge linkage to between node1 and
    // node2 in the direction indicated by direction argument.
    protected void remove_edge_linkage(long node1, long node2, int direction, bool word_end, int unichar_id)
    {
        List<ulong>? edge_vec = null;
        long edge_index = 0;
        if (node1 == 0 && direction == BACKWARD_EDGE)
        {
            // The root backwards node is huge and unsorted, so look the edge up in
            // root_back_index_ instead of searching it linearly.
            if (!root_back_index_.TryGetValue(root_back_key(node2, unichar_id), out edge_index))
            {
                throw new TessErrorException("Trie.remove_edge_linkage: it != root_back_index_.end()");
            }
            edge_vec = nodes_[(int)node1].backward_edges;
            root_back_index_.Remove(root_back_key(node2, unichar_id));
        }
        else
        {
            if (!edge_char_of(node1, node2, direction, word_end, unichar_id, out edge_vec, out edge_index))
            {
                throw new TessErrorException("Trie.remove_edge_linkage: edge_char_of");
            }
        }
        if (debug_level_ > 1)
        {
            TessLog.TPrintf("removed edge in nodes_[" + REF(node1) + "]: " + edge_rec_string(edge_vec[(int)edge_index]) + "\n");
        }
        if (direction == FORWARD_EDGE)
        {
            nodes_[(int)node1].forward_edges.RemoveAt((int)edge_index);
        }
        else if (node1 == 0)
        {
            KillEdge(ref edge_at(nodes_[(int)node1].backward_edges, edge_index));
            root_back_freelist_.Add(edge_index);
        }
        else
        {
            nodes_[(int)node1].backward_edges.RemoveAt((int)edge_index);
        }
        --num_edges_;
    }

    // trie.h: Trie::remove_edge. Removes forward edge linkage from node1 to node2 and the
    // corresponding backward edge linkage in the other direction.
    protected void remove_edge(long node1, long node2, bool word_end, int unichar_id)
    {
        remove_edge_linkage(node1, node2, FORWARD_EDGE, word_end, unichar_id);
        remove_edge_linkage(node2, node1, BACKWARD_EDGE, word_end, unichar_id);
    }

    // The byte at the index of a C string held in an array without the terminating NUL.
    private static byte CharAt(byte[] str, int index)
    {
        return index < str.Length ? str[index] : (byte)0;
    }

    // helpers.h: chomp_string on a C string held in an array: the string ends at the first NUL
    // byte, and trailing '\n' and '\r' are removed.
    private static byte[] chomp_string(byte[] line)
    {
        var length = Array.IndexOf(line, (byte)0);
        if (length < 0)
        {
            length = line.Length;
        }
        var last_index = length - 1;
        while (last_index >= 0 && (line[last_index] == (byte)'\n' || line[last_index] == (byte)'\r'))
        {
            last_index--;
        }
        var result = new byte[last_index + 1];
        Array.Copy(line, result, result.Length);
        return result;
    }

    // C library fgets over a byte array that holds the whole file: reads at most size - 1 bytes
    // and stops after a '\n' (which is kept). Returns false at the end of the data when no byte
    // was read. The line is returned without the terminating NUL.
    private static bool FGets(byte[] data, ref int position, int size, out byte[] line)
    {
        if (position >= data.Length)
        {
            line = Array.Empty<byte>();
            return false;
        }
        var start = position;
        var count = 0;
        while (position < data.Length && count < size - 1)
        {
            var current = data[position++];
            count++;
            if (current == (byte)'\n')
            {
                break;
            }
        }
        line = new byte[count];
        Array.Copy(data, start, line, 0, count);
        return true;
    }
}
