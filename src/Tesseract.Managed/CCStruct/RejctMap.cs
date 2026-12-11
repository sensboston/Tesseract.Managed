// Port of Tesseract 5.5.5 src/ccstruct/rejctmap.h and src/ccstruct/rejctmap.cpp: REJ_FLAGS, REJ
// (the reject flags of one character) and REJMAP (the reject flags of a word).
//
// Not ported:
// - REJ::full_print, REJMAP::print and REJMAP::full_print: fprintf debug output to a FILE.
// - The destructors (managed objects are collected).
//
// Notes on fidelity:
// - std::bitset<32> flags is a uint: bit n is flag n. REJ is a struct, copied by value like the
//   C++ object; the REJMAP indexer returns a reference to the element, so ptr[i].setrej_xxx()
//   changes the map like C++ (REJ &operator[]).
// - REJMAP::initialise makes a new array of default (all flags clear) REJs, like make_unique<REJ[]>.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using Tesseract.CCUtil;

namespace Tesseract.CCStruct;

/// <summary>rejctmap.h: REJ_FLAGS. The order is significant (see the header comment upstream).</summary>
internal enum REJ_FLAGS
{
    /* Reject modes which are NEVER overridden */
    R_TESS_FAILURE,   // PERM Tess didn't classify
    R_SMALL_XHT,      // PERM Xht too small
    R_EDGE_CHAR,      // PERM Too close to edge of image
    R_1IL_CONFLICT,   // PERM 1Il confusion
    R_POSTNN_1IL,     // PERM 1Il unrejected by NN
    R_REJ_CBLOB,      // PERM Odd blob
    R_MM_REJECT,      // PERM Matrix match rejection (m's)
    R_BAD_REPETITION, // TEMP Repeated char which doesn't match trend

    /* Initial reject modes (pre NN_ACCEPT) */
    R_POOR_MATCH,        // TEMP Ray's original heuristic (Not used)
    R_NOT_TESS_ACCEPTED, // TEMP Tess didn't accept WERD
    R_CONTAINS_BLANKS,   // TEMP Tess failed on other chs in WERD
    R_BAD_PERMUTER,      // POTENTIAL Bad permuter for WERD

    /* Reject modes generated after NN_ACCEPT but before MM_ACCEPT */
    R_HYPHEN,       // TEMP Post NN dodgy hyphen or full stop
    R_DUBIOUS,      // TEMP Post NN dodgy chars
    R_NO_ALPHANUMS, // TEMP No alphanumerics in word after NN
    R_MOSTLY_REJ,   // TEMP Most of word rejected so rej the rest
    R_XHT_FIXUP,    // TEMP Xht tests unsure

    /* Reject modes generated after MM_ACCEPT but before QUALITY_ACCEPT */
    R_BAD_QUALITY, // TEMP Quality metrics bad for WERD

    /* Reject modes generated after QUALITY_ACCEPT but before MINIMAL_REJ accept */
    R_DOC_REJ,   // TEMP Document rejection
    R_BLOCK_REJ, // TEMP Block rejection
    R_ROW_REJ,   // TEMP Row rejection
    R_UNLV_REJ,  // TEMP ~ turned to - or ^ turned to space

    /* Accept modes which occur between the above rejection groups */
    R_NN_ACCEPT,         // NN acceptance
    R_HYPHEN_ACCEPT,     // Hyphen acceptance
    R_MM_ACCEPT,         // Matrix match acceptance
    R_QUALITY_ACCEPT,    // Accept word in good quality doc
    R_MINIMAL_REJ_ACCEPT // Accept EVERYTHING except tess failures
}

/// <summary>The reject flags of one character (rejctmap.h: REJ).</summary>
internal struct REJ
{
    /* REJECT MAP VALUES */
    internal const char MAP_ACCEPT = '1';
    internal const char MAP_REJECT_PERM = '0';
    internal const char MAP_REJECT_TEMP = '2';
    internal const char MAP_REJECT_POTENTIAL = '3';

    private uint flags; // std::bitset<32>

    // rejctmap.h: REJ::set_flag.
    private void set_flag(REJ_FLAGS rej_flag)
    {
        flags |= 1u << (int)rej_flag;
    }

    // rejctmap.h: REJ::flag.
    internal readonly bool flag(REJ_FLAGS rej_flag)
    {
        return (flags & (1u << (int)rej_flag)) != 0;
    }

    // rejctmap.h: REJ::display_char.
    internal readonly char display_char()
    {
        if (perm_rejected())
        {
            return MAP_REJECT_PERM;
        }
        else if (accept_if_good_quality())
        {
            return MAP_REJECT_POTENTIAL;
        }
        else if (rejected())
        {
            return MAP_REJECT_TEMP;
        }
        else
        {
            return MAP_ACCEPT;
        }
    }

    // rejctmap.h: REJ::perm_rejected. Is char perm reject?
    internal readonly bool perm_rejected()
    {
        return flag(REJ_FLAGS.R_TESS_FAILURE) || flag(REJ_FLAGS.R_SMALL_XHT) ||
               flag(REJ_FLAGS.R_EDGE_CHAR) || flag(REJ_FLAGS.R_1IL_CONFLICT) ||
               flag(REJ_FLAGS.R_POSTNN_1IL) || flag(REJ_FLAGS.R_REJ_CBLOB) ||
               flag(REJ_FLAGS.R_BAD_REPETITION) || flag(REJ_FLAGS.R_MM_REJECT);
    }

    // rejctmap.h: REJ::rej_before_nn_accept.
    private readonly bool rej_before_nn_accept()
    {
        return flag(REJ_FLAGS.R_POOR_MATCH) || flag(REJ_FLAGS.R_NOT_TESS_ACCEPTED) ||
               flag(REJ_FLAGS.R_CONTAINS_BLANKS) || flag(REJ_FLAGS.R_BAD_PERMUTER);
    }

    // rejctmap.h: REJ::rej_between_nn_and_mm.
    private readonly bool rej_between_nn_and_mm()
    {
        return flag(REJ_FLAGS.R_HYPHEN) || flag(REJ_FLAGS.R_DUBIOUS) ||
               flag(REJ_FLAGS.R_NO_ALPHANUMS) || flag(REJ_FLAGS.R_MOSTLY_REJ) ||
               flag(REJ_FLAGS.R_XHT_FIXUP);
    }

    // rejctmap.h: REJ::rej_between_mm_and_quality_accept.
    private readonly bool rej_between_mm_and_quality_accept()
    {
        return flag(REJ_FLAGS.R_BAD_QUALITY);
    }

    // rejctmap.h: REJ::rej_between_quality_and_minimal_rej_accept.
    private readonly bool rej_between_quality_and_minimal_rej_accept()
    {
        return flag(REJ_FLAGS.R_DOC_REJ) || flag(REJ_FLAGS.R_BLOCK_REJ) ||
               flag(REJ_FLAGS.R_ROW_REJ) || flag(REJ_FLAGS.R_UNLV_REJ);
    }

    // rejctmap.h: REJ::rej_before_mm_accept.
    private readonly bool rej_before_mm_accept()
    {
        return rej_between_nn_and_mm() ||
               (rej_before_nn_accept() && !flag(REJ_FLAGS.R_NN_ACCEPT) &&
                !flag(REJ_FLAGS.R_HYPHEN_ACCEPT));
    }

    // rejctmap.h: REJ::rej_before_quality_accept.
    private readonly bool rej_before_quality_accept()
    {
        return rej_between_mm_and_quality_accept() ||
               (!flag(REJ_FLAGS.R_MM_ACCEPT) && rej_before_mm_accept());
    }

    // rejctmap.h: REJ::rejected. Is char rejected?
    internal readonly bool rejected()
    {
        if (flag(REJ_FLAGS.R_MINIMAL_REJ_ACCEPT))
        {
            return false;
        }
        else
        {
            return perm_rejected() || rej_between_quality_and_minimal_rej_accept() ||
                   (!flag(REJ_FLAGS.R_QUALITY_ACCEPT) && rej_before_quality_accept());
        }
    }

    // rejctmap.h: REJ::accept_if_good_quality. Potential rej?
    internal readonly bool accept_if_good_quality()
    {
        return rejected() && !perm_rejected() && flag(REJ_FLAGS.R_BAD_PERMUTER) &&
               !flag(REJ_FLAGS.R_POOR_MATCH) && !flag(REJ_FLAGS.R_NOT_TESS_ACCEPTED) &&
               !flag(REJ_FLAGS.R_CONTAINS_BLANKS) &&
               (!rej_between_nn_and_mm() && !rej_between_mm_and_quality_accept() &&
                !rej_between_quality_and_minimal_rej_accept());
    }

    // rejctmap.h: REJ::setrej_tess_failure. Tess generated blank.
    internal void setrej_tess_failure()
    {
        set_flag(REJ_FLAGS.R_TESS_FAILURE);
    }

    // rejctmap.h: REJ::setrej_small_xht. Small xht char/wd.
    internal void setrej_small_xht()
    {
        set_flag(REJ_FLAGS.R_SMALL_XHT);
    }

    // rejctmap.h: REJ::setrej_edge_char. Close to image edge.
    internal void setrej_edge_char()
    {
        set_flag(REJ_FLAGS.R_EDGE_CHAR);
    }

    // rejctmap.h: REJ::setrej_1Il_conflict. Initial reject map.
    internal void setrej_1Il_conflict()
    {
        set_flag(REJ_FLAGS.R_1IL_CONFLICT);
    }

    // rejctmap.h: REJ::setrej_postNN_1Il. 1Il after NN.
    internal void setrej_postNN_1Il()
    {
        set_flag(REJ_FLAGS.R_POSTNN_1IL);
    }

    // rejctmap.h: REJ::setrej_rej_cblob. Insert duff blob.
    internal void setrej_rej_cblob()
    {
        set_flag(REJ_FLAGS.R_REJ_CBLOB);
    }

    // rejctmap.h: REJ::setrej_mm_reject. Matrix matcher.
    internal void setrej_mm_reject()
    {
        set_flag(REJ_FLAGS.R_MM_REJECT);
    }

    // rejctmap.h: REJ::setrej_bad_repetition. Odd repeated char.
    internal void setrej_bad_repetition()
    {
        set_flag(REJ_FLAGS.R_BAD_REPETITION);
    }

    // rejctmap.h: REJ::setrej_poor_match. Failed Rays heuristic.
    internal void setrej_poor_match()
    {
        set_flag(REJ_FLAGS.R_POOR_MATCH);
    }

    // rejctmap.h: REJ::setrej_not_tess_accepted.
    internal void setrej_not_tess_accepted()
    {
        set_flag(REJ_FLAGS.R_NOT_TESS_ACCEPTED);
    }

    // rejctmap.h: REJ::setrej_contains_blanks.
    internal void setrej_contains_blanks()
    {
        set_flag(REJ_FLAGS.R_CONTAINS_BLANKS);
    }

    // rejctmap.h: REJ::setrej_bad_permuter. POTENTIAL reject_word.
    internal void setrej_bad_permuter()
    {
        set_flag(REJ_FLAGS.R_BAD_PERMUTER);
    }

    // rejctmap.h: REJ::setrej_hyphen. PostNN dubious hyphen or .
    internal void setrej_hyphen()
    {
        set_flag(REJ_FLAGS.R_HYPHEN);
    }

    // rejctmap.h: REJ::setrej_dubious. PostNN dubious limit.
    internal void setrej_dubious()
    {
        set_flag(REJ_FLAGS.R_DUBIOUS);
    }

    // rejctmap.h: REJ::setrej_no_alphanums. TEMP reject_word.
    internal void setrej_no_alphanums()
    {
        set_flag(REJ_FLAGS.R_NO_ALPHANUMS);
    }

    // rejctmap.h: REJ::setrej_mostly_rej. TEMP reject_word.
    internal void setrej_mostly_rej()
    {
        set_flag(REJ_FLAGS.R_MOSTLY_REJ);
    }

    // rejctmap.h: REJ::setrej_xht_fixup. Xht fixup.
    internal void setrej_xht_fixup()
    {
        set_flag(REJ_FLAGS.R_XHT_FIXUP);
    }

    // rejctmap.h: REJ::setrej_bad_quality. TEMP reject_word.
    internal void setrej_bad_quality()
    {
        set_flag(REJ_FLAGS.R_BAD_QUALITY);
    }

    // rejctmap.h: REJ::setrej_doc_rej. TEMP reject_word.
    internal void setrej_doc_rej()
    {
        set_flag(REJ_FLAGS.R_DOC_REJ);
    }

    // rejctmap.h: REJ::setrej_block_rej. TEMP reject_word.
    internal void setrej_block_rej()
    {
        set_flag(REJ_FLAGS.R_BLOCK_REJ);
    }

    // rejctmap.h: REJ::setrej_row_rej. TEMP reject_word.
    internal void setrej_row_rej()
    {
        set_flag(REJ_FLAGS.R_ROW_REJ);
    }

    // rejctmap.h: REJ::setrej_unlv_rej. TEMP reject_word.
    internal void setrej_unlv_rej()
    {
        set_flag(REJ_FLAGS.R_UNLV_REJ);
    }

    // rejctmap.h: REJ::setrej_hyphen_accept. NN flipped a char.
    internal void setrej_hyphen_accept()
    {
        set_flag(REJ_FLAGS.R_HYPHEN_ACCEPT);
    }

    // rejctmap.h: REJ::setrej_nn_accept. NN flipped a char.
    internal void setrej_nn_accept()
    {
        set_flag(REJ_FLAGS.R_NN_ACCEPT);
    }

    // rejctmap.h: REJ::setrej_mm_accept. Matrix matcher.
    internal void setrej_mm_accept()
    {
        set_flag(REJ_FLAGS.R_MM_ACCEPT);
    }

    // rejctmap.h: REJ::setrej_quality_accept. Quality flip a char.
    internal void setrej_quality_accept()
    {
        set_flag(REJ_FLAGS.R_QUALITY_ACCEPT);
    }

    // rejctmap.h: REJ::setrej_minimal_rej_accept.
    internal void setrej_minimal_rej_accept()
    {
        set_flag(REJ_FLAGS.R_MINIMAL_REJ_ACCEPT);
    }

    // rejctmap.h: REJ::accepted. Is char accepted?
    internal readonly bool accepted()
    {
        return !rejected();
    }

    // rejctmap.h: REJ::recoverable.
    internal readonly bool recoverable()
    {
        return rejected() && !perm_rejected();
    }
}

/// <summary>The reject map of a word: one REJ per character (rejctmap.h: REJMAP).</summary>
internal sealed class REJMAP
{
    private REJ[]? ptr;     // ptr to the chars
    private uint len = 0;   // Number of chars

    // rejctmap.h: REJMAP::REJMAP() = default.
    internal REJMAP()
    {
    }

    // rejctmap.h: REJMAP::REJMAP(const REJMAP &rejmap).
    internal REJMAP(REJMAP rejmap)
    {
        operator_assign(rejmap);
    }

    // rejctmap.cpp: REJMAP::operator=.
    internal REJMAP operator_assign(REJMAP source)
    {
        initialise(source.len);
        for (uint i = 0; i < len; i++)
        {
            ptr![i] = source.ptr![i];
        }
        return this;
    }

    // rejctmap.cpp: REJMAP::initialise.
    internal void initialise(uint length)
    {
        ptr = new REJ[length];
        len = length;
    }

    // rejctmap.h: REJMAP::operator[]. Access function.
    internal ref REJ this[uint index]
    {
        get
        {
            if (!(index < len))
            {
                throw new TessErrorException("REJMAP.operator[]: ASSERT_HOST(index < len) failed.");
            }
            return ref ptr![index]; // no bounds checks
        }
    }

    // rejctmap.h: REJMAP::length. Map length.
    internal uint length()
    {
        return len;
    }

    // rejctmap.cpp: REJMAP::accept_count. How many accepted?
    internal int accept_count()
    {
        int count = 0;
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                count++;
            }
        }
        return count;
    }

    // rejctmap.h: REJMAP::reject_count. How many rejects?
    internal int reject_count()
    {
        return unchecked((int)(len - (uint)accept_count()));
    }

    // rejctmap.cpp: REJMAP::remove_pos. Cut out an element.
    internal void remove_pos(uint pos)
    {
        if (!(pos < len))
        {
            throw new TessErrorException("REJMAP.remove_pos: ASSERT_HOST(pos < len) failed.");
        }
        if (!(len > 0))
        {
            throw new TessErrorException("REJMAP.remove_pos: ASSERT_HOST(len > 0) failed.");
        }

        len--;
        for (; pos < len; pos++)
        {
            ptr![pos] = ptr[pos + 1];
        }
    }

    // rejctmap.cpp: REJMAP::recoverable_rejects. Any non perm rejs?
    internal bool recoverable_rejects()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].recoverable())
            {
                return true;
            }
        }
        return false;
    }

    // rejctmap.cpp: REJMAP::quality_recoverable_rejects. Any potential rejs?
    internal bool quality_recoverable_rejects()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accept_if_good_quality())
            {
                return true;
            }
        }
        return false;
    }

    // rejctmap.cpp: REJMAP::rej_word_small_xht. Reject whole word.
    internal void rej_word_small_xht()
    {
        for (uint i = 0; i < len; i++)
        {
            ptr![i].setrej_small_xht();
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_tess_failure. Reject whole word.
    internal void rej_word_tess_failure()
    {
        for (uint i = 0; i < len; i++)
        {
            ptr![i].setrej_tess_failure();
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_not_tess_accepted. Reject whole word.
    internal void rej_word_not_tess_accepted()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_not_tess_accepted();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_contains_blanks. Reject whole word.
    internal void rej_word_contains_blanks()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_contains_blanks();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_bad_permuter. Reject whole word.
    internal void rej_word_bad_permuter()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_bad_permuter();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_xht_fixup. Reject whole word.
    internal void rej_word_xht_fixup()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_xht_fixup();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_no_alphanums. Reject whole word.
    internal void rej_word_no_alphanums()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_no_alphanums();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_mostly_rej. Reject whole word.
    internal void rej_word_mostly_rej()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_mostly_rej();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_bad_quality. Reject whole word.
    internal void rej_word_bad_quality()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_bad_quality();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_doc_rej. Reject whole word.
    internal void rej_word_doc_rej()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_doc_rej();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_block_rej. Reject whole word.
    internal void rej_word_block_rej()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_block_rej();
            }
        }
    }

    // rejctmap.cpp: REJMAP::rej_word_row_rej. Reject whole word.
    internal void rej_word_row_rej()
    {
        for (uint i = 0; i < len; i++)
        {
            if (ptr![i].accepted())
            {
                ptr[i].setrej_row_rej();
            }
        }
    }
}
