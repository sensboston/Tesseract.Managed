// Port of Tesseract 5.5.5 src/ccstruct/werd.h and werd.cpp: the word (WERD), its flag enums and
// the word comparator.
//
// Not ported:
// - WERD::print: tprintf debug output of the word metadata.
// - WERD::plot (both overloads), WERD::NextColor, WERD::plot_rej_blobs: ScrollView drawing,
//   compiled out with GRAPHICS_DISABLED (with the FIRST_COLOUR, LAST_COLOUR and CHILD_COLOUR macros).
// - The destructor and the delete calls: the managed objects are collected.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - WERD_LIST is an ELIST2 (doubly linked) upstream: IntrusiveList here; the blob lists are ELISTs.
// - std::bitset<16> flags and disp_flags are ushort values; flag(mask) tests the bit, set_flag
//   sets or clears it.
// - script_id_ is an int16_t: set_script_id(int) narrows like the C++ assignment.
// - operator= (operator_assign) resets the link and does not copy disp_flags, like upstream;
//   shallow_copy copies blanks, flags and the text only (not script_id_).
// - WERD::AddSelectedOutlines takes the C++ std::vector arguments as arrays and the optional
//   bool* make_next_word_fuzzy as a StrongBox (null for nullptr).
// - tprintf in ConstructWerdWithNewBlobs goes to TessLog.

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_BLOB_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;

namespace Tesseract.CCStruct;

/// <summary>werd.h: WERD_FLAGS.</summary>
internal enum WERD_FLAGS
{
    W_SEGMENTED,          // correctly segmented
    W_ITALIC,             // italic text
    W_BOLD,               // bold text
    W_BOL,                // start of line
    W_EOL,                // end of line
    W_NORMALIZED,         // flags
    W_SCRIPT_HAS_XHEIGHT, // x-height concept makes sense.
    W_SCRIPT_IS_LATIN,    // Special case latin for y. splitting.
    W_DONT_CHOP,          // fixed pitch chopped
    W_REP_CHAR,           // repeated character
    W_FUZZY_SP,           // fuzzy space
    W_FUZZY_NON,          // fuzzy nonspace
    W_INVERSE,            // white on black
}

/// <summary>werd.h: DISPLAY_FLAGS.</summary>
internal enum DISPLAY_FLAGS
{
    /* Display flags bit number allocations */
    DF_BOX,          // Bounding box
    DF_TEXT,         // Correct ascii
    DF_POLYGONAL,    // Polyg approx
    DF_EDGE_STEP,    // Edge steps
    DF_BN_POLYGONAL, // BL normalisd polyapx
    DF_BLAMER,       // Blamer information
}

/// <summary>A word: lists of good and rejected blobs with flags.</summary>
internal sealed class WERD : IntrusiveList<WERD>.Link
{
    private byte blanks = 0;                                    // no of blanks
    private ushort flags;                                       // flags about word (bitset<16>)
    private ushort disp_flags;                                  // display flags (bitset<16>)
    private short script_id_ = 0;                               // From unicharset.
    private string correct = "";                                // correct text
    private readonly C_BLOB_LIST cblobs = new C_BLOB_LIST();    // compacted blobs
    private readonly C_BLOB_LIST rej_cblobs = new C_BLOB_LIST();// DUFF blobs

    // werd.h: WERD::WERD() = default.
    internal WERD()
    {
    }

    // werd.cpp: WERD::WERD(C_BLOB_LIST *blob_list, uint8_t blank_count, const char *text).
    // Constructor to build a WERD from a list of C_BLOBs.
    //   blob_list     The C_BLOBs (in word order) are not copied; we take its elements and put
    //                 them in our lists.
    //   blank_count   blanks in front of the word
    //   text          correct text
    internal WERD(C_BLOB_LIST blob_list, byte blank_count, string? text)
    {
        blanks = blank_count;
        flags = 0;
        script_id_ = 0;
        correct = text ?? "";
        C_BLOB_IT start_it = new C_BLOB_IT(cblobs);
        C_BLOB_IT rej_cblob_it = new C_BLOB_IT(rej_cblobs);
        C_OUTLINE_IT c_outline_it = new C_OUTLINE_IT();
        int inverted_vote = 0;
        int non_inverted_vote = 0;

        // Move blob_list's elements into cblobs.
        start_it.AddListAfter(blob_list);

        /*
        Set white on black flag for the WERD, moving any duff blobs onto the
        rej_cblobs list.
        First, walk the cblobs checking the inverse flag for each outline of each
        cblob. If a cblob has inconsistent flag settings for its different
        outlines, move the blob to the reject list. Otherwise, increment the
        appropriate w-on-b or b-on-w vote for the word.

        Now set the inversion flag for the WERD by maximum vote.

        Walk the blobs again, moving any blob whose inversion flag does not agree
        with the concencus onto the reject list.
        */
        start_it.SetToList(cblobs);
        if (start_it.Empty())
        {
            return;
        }
        for (start_it.MarkCyclePt(); !start_it.CycledList(); start_it.Forward())
        {
            bool reject_blob = false;
            bool blob_inverted;

            c_outline_it.SetToList(start_it.Data().out_list());
            blob_inverted = c_outline_it.Data().flag(C_OUTLINE_FLAGS.COUT_INVERSE);
            for (c_outline_it.MarkCyclePt(); !c_outline_it.CycledList() && !reject_blob;
                 c_outline_it.Forward())
            {
                reject_blob = c_outline_it.Data().flag(C_OUTLINE_FLAGS.COUT_INVERSE) != blob_inverted;
            }
            if (reject_blob)
            {
                rej_cblob_it.AddAfterThenMove(start_it.Extract()!);
            }
            else
            {
                if (blob_inverted)
                {
                    inverted_vote++;
                }
                else
                {
                    non_inverted_vote++;
                }
            }
        }

        set_bit(ref flags, WERD_FLAGS.W_INVERSE, inverted_vote > non_inverted_vote);

        start_it.SetToList(cblobs);
        if (start_it.Empty())
        {
            return;
        }
        for (start_it.MarkCyclePt(); !start_it.CycledList(); start_it.Forward())
        {
            c_outline_it.SetToList(start_it.Data().out_list());
            if (c_outline_it.Data().flag(C_OUTLINE_FLAGS.COUT_INVERSE) != flag(WERD_FLAGS.W_INVERSE))
            {
                rej_cblob_it.AddAfterThenMove(start_it.Extract()!);
            }
        }
    }

    // werd.cpp: WERD::WERD(C_BLOB_LIST *blob_list, WERD *clone).
    // Constructor to build a WERD from a list of C_BLOBs. The C_BLOBs are not copied so the source
    // list is emptied.
    //   blob_list   In word order
    //   clone       Source of flags
    internal WERD(C_BLOB_LIST blob_list, WERD clone)
    {
        flags = clone.flags;
        script_id_ = clone.script_id_;
        correct = clone.correct;
        C_BLOB_IT start_it = new C_BLOB_IT(blob_list); // iterator
        C_BLOB_IT end_it = new C_BLOB_IT(blob_list);   // another

        while (!end_it.AtLast())
        {
            end_it.Forward(); // move to last
        }
        cblobs.AssignToSublist(start_it, end_it);
        // move to our list
        blanks = clone.blanks;
        //      fprintf(stderr,"Wrong constructor!!!!\n");
    }

    // werd.cpp: WERD::ConstructFromSingleBlob.
    // Construct a WERD from a single_blob and clone the flags from this. W_BOL and W_EOL flags are
    // set according to the given values.
    internal WERD ConstructFromSingleBlob(bool bol, bool eol, C_BLOB blob)
    {
        C_BLOB_LIST temp_blobs = new C_BLOB_LIST();
        C_BLOB_IT temp_it = new C_BLOB_IT(temp_blobs);
        temp_it.AddAfterThenMove(blob);
        WERD blob_word = new WERD(temp_blobs, this);
        blob_word.set_flag(WERD_FLAGS.W_BOL, bol);
        blob_word.set_flag(WERD_FLAGS.W_EOL, eol);
        return blob_word;
    }

    // werd.h: WERD::rej_cblob_list. Accessors for reject / DUFF blobs in various formats.
    internal C_BLOB_LIST rej_cblob_list()
    {
        // compact format
        return rej_cblobs;
    }

    // werd.h: WERD::cblob_list. Accessors for good blobs in various formats.
    internal C_BLOB_LIST cblob_list()
    {
        // get compact blobs
        return cblobs;
    }

    // werd.h: WERD::space.
    internal byte space()
    {
        // access function
        return blanks;
    }

    // werd.h: WERD::set_blanks.
    internal void set_blanks(byte new_blanks)
    {
        blanks = new_blanks;
    }

    // werd.h: WERD::script_id.
    internal int script_id()
    {
        return script_id_;
    }

    // werd.h: WERD::set_script_id.
    internal void set_script_id(int id)
    {
        script_id_ = unchecked((short)id);
    }

    // werd.cpp: WERD::bounding_box.
    // Return the bounding box of the WERD, including all the dots. This is quite a mess to compute!
    // ORIGINALLY, REJECT CBLOBS WERE EXCLUDED, however, this led to bugs when the words on the row
    // were re-sorted. The original words were built with reject blobs included. The FUZZY SPACE
    // flags were set accordingly. If ALL the blobs in a word are rejected the BB for the word is
    // nullptr, causing the sort to screw up, leading to the erroneous possibility of the first word
    // in a row being marked as FUZZY space.
    internal TBOX bounding_box()
    {
        return restricted_bounding_box(true, true);
    }

    // werd.cpp: WERD::restricted_bounding_box.
    // Returns the bounding box including the desired combination of upper and lower
    // noise/diacritic elements.
    internal TBOX restricted_bounding_box(bool upper_dots, bool lower_dots)
    {
        TBOX box = true_bounding_box();
        int bottom = box.bottom();
        int top = box.top();
        // This is a read-only iteration of the rejected blobs.
        C_BLOB_IT it = new C_BLOB_IT(rej_cblobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            TBOX dot_box = it.Data().bounding_box();
            if ((upper_dots || dot_box.bottom() <= top) && (lower_dots || dot_box.top() >= bottom))
            {
                box += dot_box;
            }
        }
        return box;
    }

    // werd.cpp: WERD::true_bounding_box. Returns the bounding box of only the good blobs.
    internal TBOX true_bounding_box()
    {
        TBOX box = new TBOX(); // box being built
        // This is a read-only iteration of the good blobs.
        C_BLOB_IT it = new C_BLOB_IT(cblobs);
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            box += it.Data().bounding_box();
        }
        return box;
    }

    // werd.h: WERD::text.
    internal string text()
    {
        return correct;
    }

    // werd.h: WERD::set_text.
    internal void set_text(string new_text)
    {
        correct = new_text;
    }

    // werd.h: WERD::flag.
    internal bool flag(WERD_FLAGS mask)
    {
        return (flags & (1 << (int)mask)) != 0;
    }

    // werd.h: WERD::set_flag.
    internal void set_flag(WERD_FLAGS mask, bool value)
    {
        set_bit(ref flags, mask, value);
    }

    // werd.h: WERD::display_flag.
    internal bool display_flag(byte flag)
    {
        return (disp_flags & (1 << flag)) != 0;
    }

    // werd.h: WERD::set_display_flag.
    internal void set_display_flag(byte flag, bool value)
    {
        if (value)
        {
            disp_flags = (ushort)(disp_flags | (1 << flag));
        }
        else
        {
            disp_flags = (ushort)(disp_flags & ~(1 << flag));
        }
    }

    // std::bitset<16>::set(pos, value) on a mask given as an enumerator.
    private static void set_bit(ref ushort bits, WERD_FLAGS mask, bool value)
    {
        if (value)
        {
            bits = (ushort)(bits | (1 << (int)mask));
        }
        else
        {
            bits = (ushort)(bits & ~(1 << (int)mask));
        }
    }

    // werd.cpp: WERD::move. Reposition WERD by vector. NOTE!! REJECT CBLOBS ARE NOT MOVED.
    internal void move(ICOORD vec)
    {
        C_BLOB_IT cblob_it = new C_BLOB_IT(cblobs); // cblob iterator

        for (cblob_it.MarkCyclePt(); !cblob_it.CycledList(); cblob_it.Forward())
        {
            cblob_it.Data().move(vec);
        }
    }

    // werd.cpp: WERD::join_on. Join other word onto this one. Delete the old word.
    internal void join_on(WERD other)
    {
        C_BLOB_IT blob_it = new C_BLOB_IT(cblobs);
        C_BLOB_IT src_it = new C_BLOB_IT(other.cblobs);
        C_BLOB_IT rej_cblob_it = new C_BLOB_IT(rej_cblobs);
        C_BLOB_IT src_rej_it = new C_BLOB_IT(other.rej_cblobs);

        while (!src_it.Empty())
        {
            blob_it.AddToEnd(src_it.Extract()!);
            src_it.Forward();
        }
        while (!src_rej_it.Empty())
        {
            rej_cblob_it.AddToEnd(src_rej_it.Extract()!);
            src_rej_it.Forward();
        }
    }

    // werd.cpp: WERD::copy_on. Copy blobs from other word onto this one.
    internal void copy_on(WERD other)
    {
        bool reversed = other.bounding_box().left() < bounding_box().left();
        C_BLOB_IT c_blob_it = new C_BLOB_IT(cblobs);
        C_BLOB_LIST c_blobs = new C_BLOB_LIST();

        c_blobs.DeepCopy(other.cblobs, C_BLOB.deep_copy);
        if (reversed)
        {
            c_blob_it.AddListBefore(c_blobs);
        }
        else
        {
            c_blob_it.MoveToLast();
            c_blob_it.AddListAfter(c_blobs);
        }
        if (!other.rej_cblobs.Empty())
        {
            C_BLOB_IT rej_c_blob_it = new C_BLOB_IT(rej_cblobs);
            C_BLOB_LIST new_rej_c_blobs = new C_BLOB_LIST();

            new_rej_c_blobs.DeepCopy(other.rej_cblobs, C_BLOB.deep_copy);
            if (reversed)
            {
                rej_c_blob_it.AddListBefore(new_rej_c_blobs);
            }
            else
            {
                rej_c_blob_it.MoveToLast();
                rej_c_blob_it.AddListAfter(new_rej_c_blobs);
            }
        }
    }

    // werd.cpp: WERD::shallow_copy. Make a shallow copy of a word.
    internal WERD shallow_copy()
    {
        WERD new_word = new WERD();

        new_word.blanks = blanks;
        new_word.flags = flags;
        new_word.correct = correct;
        return new_word;
    }

    // werd.cpp: WERD::operator=. Assign a word, DEEP copying the blob list.
    internal WERD operator_assign(WERD source)
    {
        // this->ELIST2<WERD>::LINK::operator=(source): the link of the target is reset.
        prev = null;
        next = null;
        blanks = source.blanks;
        flags = source.flags;
        script_id_ = source.script_id_;
        correct = source.correct;
        cblobs.Clear();
        cblobs.DeepCopy(source.cblobs, C_BLOB.deep_copy);
        rej_cblobs.Clear();
        rej_cblobs.DeepCopy(source.rej_cblobs, C_BLOB.deep_copy);
        return this;
    }

    // werd.cpp: word_comparator.
    // Word comparator used to sort a word list so that words are in increasing order of left edge.
    internal static int word_comparator(WERD word1, WERD word2)
    {
        return word1.bounding_box().left() - word2.bounding_box().left();
    }

    // werd.cpp: WERD::ConstructWerdWithNewBlobs.
    // This method returns a new werd constructed using the blobs in the input all_blobs list, which
    // correspond to the blobs in this werd object. The blobs used to construct the new word are
    // consumed and removed from the input all_blobs list.
    // Returns null if the word couldn't be constructed.
    // Returns original blobs for which no matches were found in the output list orphan_blobs
    // (appends).
    internal WERD? ConstructWerdWithNewBlobs(C_BLOB_LIST all_blobs, C_BLOB_LIST? orphan_blobs)
    {
        C_BLOB_LIST current_blob_list = new C_BLOB_LIST();
        C_BLOB_IT werd_blobs_it = new C_BLOB_IT(current_blob_list);
        // Add the word's c_blobs.
        werd_blobs_it.AddListAfter(cblob_list());

        // New blob list. These contain the blobs which will form the new word.
        C_BLOB_LIST new_werd_blobs = new C_BLOB_LIST();
        C_BLOB_IT new_blobs_it = new C_BLOB_IT(new_werd_blobs);

        // not_found_blobs contains the list of current word's blobs for which a corresponding blob
        // wasn't found in the input all_blobs list.
        C_BLOB_LIST not_found_blobs = new C_BLOB_LIST();
        C_BLOB_IT not_found_it = new C_BLOB_IT(not_found_blobs);
        not_found_it.MoveToLast();

        werd_blobs_it.MoveToFirst();
        for (werd_blobs_it.MarkCyclePt(); !werd_blobs_it.CycledList(); werd_blobs_it.Forward())
        {
            C_BLOB werd_blob = werd_blobs_it.Extract()!;
            TBOX werd_blob_box = werd_blob.bounding_box();
            bool found = false;
            // Now find the corresponding blob for this blob in the all_blobs list. For now, follow
            // the inefficient method of pairwise comparisons. Ideally, one can pre-bucket the blobs
            // by row.
            C_BLOB_IT all_blobs_it = new C_BLOB_IT(all_blobs);
            for (all_blobs_it.MarkCyclePt(); !all_blobs_it.CycledList(); all_blobs_it.Forward())
            {
                C_BLOB a_blob = all_blobs_it.Data();
                // Compute the overlap of the two blobs. If major, a_blob should be added to the
                // new blobs list.
                TBOX a_blob_box = a_blob.bounding_box();
                if (a_blob_box.null_box())
                {
                    TessLog.TPrintf("Bounding box couldn't be ascertained\n");
                }
                if (werd_blob_box.contains(a_blob_box) || werd_blob_box.major_overlap(a_blob_box))
                {
                    // Old blobs are from minimal splits, therefore are expected to be bigger. The
                    // new small blobs should cover a significant portion. This is it.
                    all_blobs_it.Extract();
                    new_blobs_it.AddAfterThenMove(a_blob);
                    found = true;
                }
            }
            if (!found)
            {
                not_found_it.AddAfterThenMove(werd_blob);
            }
        }
        // Iterate over all not found blobs. Some of them may be due to under-segmentation (which is
        // OK, since the corresponding blob is already in the list in that case.
        not_found_it.MoveToFirst();
        for (not_found_it.MarkCyclePt(); !not_found_it.CycledList(); not_found_it.Forward())
        {
            C_BLOB not_found = not_found_it.Data();
            TBOX not_found_box = not_found.bounding_box();
            C_BLOB_IT existing_blobs_it = new C_BLOB_IT(new_blobs_it);
            for (existing_blobs_it.MarkCyclePt(); !existing_blobs_it.CycledList();
                 existing_blobs_it.Forward())
            {
                C_BLOB a_blob = existing_blobs_it.Data();
                TBOX a_blob_box = a_blob.bounding_box();
                if ((not_found_box.major_overlap(a_blob_box) || a_blob_box.major_overlap(not_found_box)) &&
                    not_found_box.y_overlap_fraction(a_blob_box) > 0.8)
                {
                    // Already taken care of.
                    not_found_it.Extract();
                    break;
                }
            }
        }
        if (orphan_blobs != null)
        {
            C_BLOB_IT orphan_blobs_it = new C_BLOB_IT(orphan_blobs);
            orphan_blobs_it.MoveToLast();
            orphan_blobs_it.AddListAfter(not_found_blobs);
        }

        // New blobs are ready. Create a new werd object with these.
        WERD? new_werd = null;
        if (!new_werd_blobs.Empty())
        {
            new_werd = new WERD(new_werd_blobs, this);
        }
        else
        {
            // Add the blobs back to this word so that it can be reused.
            C_BLOB_IT this_list_it = new C_BLOB_IT(cblob_list());
            this_list_it.AddListAfter(not_found_blobs);
        }
        return new_werd;
    }

    // werd.cpp: WERD::CleanNoise.
    // Removes noise from the word by moving small outlines to the rej_cblobs list, based on the
    // size_threshold.
    internal void CleanNoise(float size_threshold)
    {
        C_BLOB_IT blob_it = new C_BLOB_IT(cblobs);
        C_BLOB_IT rej_it = new C_BLOB_IT(rej_cblobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            C_BLOB blob = blob_it.Data();
            C_OUTLINE_IT ol_it = new C_OUTLINE_IT(blob.out_list());
            for (ol_it.MarkCyclePt(); !ol_it.CycledList(); ol_it.Forward())
            {
                C_OUTLINE outline = ol_it.Data();
                TBOX ol_box = outline.bounding_box();
                int ol_size = ol_box.width() > ol_box.height() ? ol_box.width() : ol_box.height();
                if (ol_size < size_threshold)
                {
                    // This outline is too small. Move it to a separate blob in the reject blobs list.
                    C_BLOB rej_blob = new C_BLOB(ol_it.Extract()!);
                    rej_it.AddAfterThenMove(rej_blob);
                }
            }
            if (blob.out_list().Empty())
            {
                blob_it.Extract();
            }
        }
    }

    // werd.cpp: WERD::GetNoiseOutlines.
    // Extracts all the noise outlines and stuffs the pointers into the given vector of outlines.
    // Afterwards, the outlines vector owns the pointers.
    internal void GetNoiseOutlines(List<C_OUTLINE> outlines)
    {
        C_BLOB_IT rej_it = new C_BLOB_IT(rej_cblobs);
        for (rej_it.MarkCyclePt(); !rej_it.Empty(); rej_it.Forward())
        {
            C_BLOB blob = rej_it.Extract()!;
            C_OUTLINE_IT ol_it = new C_OUTLINE_IT(blob.out_list());
            outlines.Add(ol_it.Extract()!);
        }
    }

    // werd.cpp: WERD::AddSelectedOutlines.
    // Adds the selected outlines to the indicated real blobs, and puts the rest back in rej_cblobs
    // where they came from. Where the target_blobs entry is null, a run of wanted outlines is put
    // into a single new blob. Ownership of the outlines is transferred back to the word.
    // Returns true if any new blob was added to the start of the word, which suggests that it might
    // need joining to the word before it, and likewise sets make_next_word_fuzzy true if any new
    // blob was added to the end.
    internal bool AddSelectedOutlines(IReadOnlyList<bool> wanted,
                                      IReadOnlyList<C_BLOB?> target_blobs,
                                      IReadOnlyList<C_OUTLINE?> outlines,
                                      StrongBox<bool>? make_next_word_fuzzy)
    {
        bool outline_added_to_start = false;
        if (make_next_word_fuzzy != null)
        {
            make_next_word_fuzzy.Value = false;
        }
        C_BLOB_IT rej_it = new C_BLOB_IT(rej_cblobs);
        for (int i = 0; i < outlines.Count; ++i)
        {
            C_OUTLINE? outline = outlines[i];
            if (outline == null)
            {
                continue; // Already used it.
            }
            if (wanted[i])
            {
                C_BLOB? target_blob = target_blobs[i];
                TBOX noise_box = outline.bounding_box();
                if (target_blob == null)
                {
                    target_blob = new C_BLOB(outline);
                    // Need to find the insertion point.
                    C_BLOB_IT blob_it = new C_BLOB_IT(cblobs);
                    for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
                    {
                        C_BLOB blob = blob_it.Data();
                        TBOX blob_box = blob.bounding_box();
                        if (blob_box.left() > noise_box.left())
                        {
                            if (blob_it.AtFirst() && !flag(WERD_FLAGS.W_FUZZY_SP) && !flag(WERD_FLAGS.W_FUZZY_NON))
                            {
                                // We might want to join this word to its predecessor.
                                outline_added_to_start = true;
                            }
                            blob_it.AddBeforeStayPut(target_blob);
                            break;
                        }
                    }
                    if (blob_it.CycledList())
                    {
                        blob_it.AddToEnd(target_blob);
                        if (make_next_word_fuzzy != null)
                        {
                            make_next_word_fuzzy.Value = true;
                        }
                    }
                    // Add all consecutive wanted, but null-blob outlines to same blob.
                    C_OUTLINE_IT ol_it = new C_OUTLINE_IT(target_blob.out_list());
                    while (i + 1 < outlines.Count && wanted[i + 1] && target_blobs[i + 1] == null)
                    {
                        ++i;
                        ol_it.AddToEnd(outlines[i]!);
                    }
                }
                else
                {
                    // Insert outline into this blob.
                    C_OUTLINE_IT ol_it = new C_OUTLINE_IT(target_blob.out_list());
                    ol_it.AddToEnd(outline);
                }
            }
            else
            {
                // Put back on noise list.
                rej_it.AddToEnd(new C_BLOB(outline));
            }
        }
        return outline_added_to_start;
    }
}
